using System.Collections.Generic;
using ModuleWheels;
using UnityEngine;

namespace ControlTorqueLab
{
    /// <summary>
    /// Detects landing gear wheel ground-contact points, identifies the rear main landing gear
    /// rotation pivot axis, determines the resting runway plane, and computes the exact
    /// tail-strike limiting point and pitch-up clearance angle.
    /// </summary>
    public static class LandingGearAnalyzer
    {
        // Cache downsampled + extrema local vertices per Unity Mesh instance ID so we avoid
        // repeatedly allocating Mesh.vertices copies every frame.
        private static readonly Dictionary<int, Vector3[]> CachedMeshSamples = new Dictionary<int, Vector3[]>();

        // Cached tail-strike scan result keyed by a lightweight geometry fingerprint
        private static int _lastGeometryFingerprint;
        private static bool _hasCachedTailStrike;
        private static bool _cachedFoundPoint;
        private static Vector3 _cachedStrikeOrigin;
        private static Vector3 _cachedStrikePoint;
        private static string _cachedStrikePartTitle;
        private static float _cachedStrikeAngleDeg;
        private static float _cachedTailAftDist;
        private static float _cachedTailHeight;

        public static void ClearCaches()
        {
            CachedMeshSamples.Clear();
            InvalidateTailStrikeCache();
        }

        public static void InvalidateTailStrikeCache()
        {
            _hasCachedTailStrike = false;
            _lastGeometryFingerprint = 0;
        }

        public static TailStrikeAnalysis Analyze(
            List<Part> parts,
            VesselMechanicsSnapshot snapshot,
            bool forceRefreshGeometry)
        {
            var result = new TailStrikeAnalysis();
            if (parts == null || parts.Count == 0)
                return result;

            // 1. Determine default ground/runway basis for SPH vs VAB
            Vector3 groundUp;
            Vector3 groundDown;
            Vector3 aftDir;
            Vector3 rightDir;

            if (Mathf.Abs(Vector3.Dot(snapshot.NoseDir, Vector3.up)) < 0.7f)
            {
                // Horizontal craft (typical SPH build): hangar floor is world horizontal
                groundUp = Vector3.up;
                groundDown = Vector3.down;
                Vector3 noseFlat = Vector3.ProjectOnPlane(snapshot.NoseDir, groundUp);
                if (noseFlat.sqrMagnitude < 1e-4f)
                    noseFlat = Vector3.forward;
                noseFlat.Normalize();

                aftDir = -noseFlat;
                // Unity left-handed cross: up x nose = right wing
                rightDir = Vector3.Cross(groundUp, noseFlat).normalized;
            }
            else
            {
                // Vertical craft (typical VAB build): belly is ventral direction
                groundDown = snapshot.VentralDir;
                groundUp = -groundDown;
                aftDir = -snapshot.NoseDir;
                rightDir = snapshot.RightDir;
            }

            // 2. Collect all landing wheels (FREE or MOTORIZED; skip lander legs)
            var rawWheelHubs = new List<RawWheelHub>();
            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p == null) continue;

                var wheelModules = p.FindModulesImplementing<ModuleWheelBase>();
                if (wheelModules == null || wheelModules.Count == 0) continue;

                for (int m = 0; m < wheelModules.Count; m++)
                {
                    ModuleWheelBase wb = wheelModules[m];
                    if (wb == null || wb.wheelType == WheelType.LEG) continue;

                    ModuleWheelDeployment deploy = p.FindModuleImplementing<ModuleWheelDeployment>();
                    bool isRetracted = deploy != null &&
                        (string.Equals(deploy.stateString, "Retracted", System.StringComparison.OrdinalIgnoreCase) ||
                         (Mathf.Abs(deploy.deployedPosition - deploy.retractedPosition) > 0.01f &&
                          Mathf.Abs(deploy.position - deploy.retractedPosition) < Mathf.Abs(deploy.position - deploy.deployedPosition)));

                    if (isRetracted)
                        result.AnyWheelRetracted = true;

                    float radius = ResolveWheelRadius(wb, p);
                    string title = p.partInfo != null ? p.partInfo.title : p.name;

                    Transform primaryHub = ResolvePrimaryWheelHub(wb, p);
                    if (primaryHub != null)
                    {
                        rawWheelHubs.Add(new RawWheelHub
                        {
                            Part = p,
                            Title = title,
                            HubPos = primaryHub.position,
                            Radius = radius,
                            IsRetracted = isRetracted
                        });
                    }

                    // Multi-wheel bogeys (e.g. LY-60 / LY-99) have a second axle (wheels2)
                    ModuleWheelBogey bogey = p.FindModuleImplementing<ModuleWheelBogey>();
                    if (bogey != null && !string.IsNullOrEmpty(bogey.wheelTransformBaseName))
                    {
                        Transform secondaryHub = p.FindModelTransform(bogey.wheelTransformBaseName);
                        if (secondaryHub != null &&
                            (primaryHub == null || (secondaryHub.position - primaryHub.position).sqrMagnitude > 0.01f))
                        {
                            rawWheelHubs.Add(new RawWheelHub
                            {
                                Part = p,
                                Title = title,
                                HubPos = secondaryHub.position,
                                Radius = radius,
                                IsRetracted = isRetracted
                            });
                        }
                    }
                }
            }

            if (rawWheelHubs.Count == 0)
                return result;

            result.HasWheels = true;

            // If in VAB and the wheels sit on the opposite side of the craft from default ventralDir, flip groundDown
            if (Mathf.Abs(Vector3.Dot(snapshot.NoseDir, Vector3.up)) >= 0.7f)
            {
                Vector3 avgHub = Vector3.zero;
                for (int i = 0; i < rawWheelHubs.Count; i++) avgHub += rawWheelHubs[i].HubPos;
                avgHub /= rawWheelHubs.Count;

                if (Vector3.Dot(avgHub - snapshot.CoM, groundDown) < 0f)
                {
                    groundDown = -groundDown;
                    groundUp = -groundUp;
                    rightDir = Vector3.Cross(groundUp, -aftDir).normalized;
                }
            }

            // 3. Build WheelContactInfo entries and find the rear-most wheel cluster
            float maxAft = float.NegativeInfinity;
            for (int i = 0; i < rawWheelHubs.Count; i++)
            {
                RawWheelHub hub = rawWheelHubs[i];
                Vector3 contact = hub.HubPos + groundDown * hub.Radius;
                float aftCoord = Vector3.Dot(contact - snapshot.CoM, aftDir);

                if (aftCoord > maxAft)
                    maxAft = aftCoord;

                result.AllWheels.Add(new WheelContactInfo
                {
                    Part = hub.Part,
                    PartTitle = hub.Title,
                    HubPosition = hub.HubPos,
                    ContactPoint = contact,
                    Radius = hub.Radius,
                    AftCoord = aftCoord,
                    IsRetracted = hub.IsRetracted
                });
            }

            result.RearWheelsAheadOfCoM = maxAft < -0.05f;

            // Cluster wheels belonging to the rear main landing gear group (within 0.85 m of rear-most tire,
            // capturing symmetric main gear pairs and both axles of a 4-wheel bogey)
            const float rearClusterTolerance = 0.85f;
            const float rearAxleTolerance = 0.25f;

            var rearParts = new HashSet<Part>();
            Vector3 pivotAxleSum = Vector3.zero;
            int pivotAxleCount = 0;

            for (int i = 0; i < result.AllWheels.Count; i++)
            {
                WheelContactInfo w = result.AllWheels[i];
                if (maxAft - w.AftCoord <= rearClusterTolerance)
                {
                    w.IsRearPivotWheel = true;
                    result.RearWheels.Add(w);
                    if (w.Part != null) rearParts.Add(w.Part);

                    // Pivot axis passes through the rear-most axle of the rear gear group
                    if (maxAft - w.AftCoord <= rearAxleTolerance)
                    {
                        pivotAxleSum += w.ContactPoint;
                        pivotAxleCount++;
                    }
                }
            }

            if (pivotAxleCount == 0)
                return result;

            result.HasRearPivot = true;
            result.PivotAxisCenter = pivotAxleSum / pivotAxleCount;
            result.PivotAxisDir = rightDir;

            // Compute visual extent of the rear-wheel pivot axis bar (extending past left/right rear wheels)
            float minLat = 0f;
            float maxLat = 0f;
            bool latInit = false;
            for (int i = 0; i < result.RearWheels.Count; i++)
            {
                float lat = Vector3.Dot(result.RearWheels[i].ContactPoint - result.PivotAxisCenter, rightDir);
                if (!latInit)
                {
                    minLat = lat;
                    maxLat = lat;
                    latInit = true;
                }
                else
                {
                    if (lat < minLat) minLat = lat;
                    if (lat > maxLat) maxLat = lat;
                }
            }

            float minHalfSpan = 1.8f;
            float pad = 1.0f;
            float leftExtent = Mathf.Min(minLat - pad, -minHalfSpan);
            float rightExtent = Mathf.Max(maxLat + pad, minHalfSpan);

            result.PivotAxisStart = result.PivotAxisCenter + rightDir * leftExtent;
            result.PivotAxisEnd = result.PivotAxisCenter + rightDir * rightExtent;

            // 4. Determine true resting runway plane using front gear + rear gear (if front gear exist)
            Vector3 runwayAft = aftDir;
            Vector3 runwayUp = groundUp;

            float lowestFrontDown = float.NegativeInfinity;
            var frontWheels = new List<WheelContactInfo>();
            for (int i = 0; i < result.AllWheels.Count; i++)
            {
                WheelContactInfo w = result.AllWheels[i];
                if (w.IsRearPivotWheel) continue;
                frontWheels.Add(w);

                float downDepth = Vector3.Dot(w.ContactPoint - result.PivotAxisCenter, groundDown);
                if (downDepth > lowestFrontDown)
                    lowestFrontDown = downDepth;
            }

            if (frontWheels.Count > 0)
            {
                Vector3 frontSum = Vector3.zero;
                int frontCount = 0;
                for (int i = 0; i < frontWheels.Count; i++)
                {
                    float downDepth = Vector3.Dot(frontWheels[i].ContactPoint - result.PivotAxisCenter, groundDown);
                    if (lowestFrontDown - downDepth <= 0.25f)
                    {
                        frontSum += frontWheels[i].ContactPoint;
                        frontCount++;
                    }
                }

                if (frontCount > 0)
                {
                    Vector3 frontContact = frontSum / frontCount;
                    Vector3 frontToRear = Vector3.ProjectOnPlane(result.PivotAxisCenter - frontContact, rightDir);
                    if (frontToRear.sqrMagnitude > 0.25f)
                    {
                        Vector3 candidateAft = frontToRear.normalized;
                        // Only accept resting slope within ~31 degrees of nominal horizontal so badly placed gear won't invert plane
                        if (Vector3.Dot(candidateAft, aftDir) > 0.85f)
                        {
                            runwayAft = candidateAft;
                            // Unity left-handed cross: right x aft = up
                            runwayUp = Vector3.Cross(rightDir, runwayAft).normalized;
                            if (Vector3.Dot(runwayUp, groundUp) < 0f)
                                runwayUp = -runwayUp;
                        }
                    }
                }
            }

            result.RunwayAftDir = runwayAft;
            result.RunwayUpDir = runwayUp;

            // 5. Find exact tail-strike critical point behind the rear landing gear
            int fingerprint = ComputeGeometryFingerprint(parts, result.PivotAxisCenter, runwayAft, runwayUp);
            if (!forceRefreshGeometry && _hasCachedTailStrike && fingerprint == _lastGeometryFingerprint)
            {
                result.HasTailStrikePoint = _cachedFoundPoint;
                result.TailStrikeOrigin = _cachedStrikeOrigin;
                result.TailStrikePoint = _cachedStrikePoint;
                result.TailStrikePartTitle = _cachedStrikePartTitle;
                result.TailStrikeAngleDeg = _cachedStrikeAngleDeg;
                result.TailAftDistance = _cachedTailAftDist;
                result.TailHeightAboveRunway = _cachedTailHeight;
            }
            else
            {
                ScanTailStrikeGeometry(parts, rearParts, result);
                _lastGeometryFingerprint = fingerprint;
                _hasCachedTailStrike = true;
                _cachedFoundPoint = result.HasTailStrikePoint;
                _cachedStrikeOrigin = result.TailStrikeOrigin;
                _cachedStrikePoint = result.TailStrikePoint;
                _cachedStrikePartTitle = result.TailStrikePartTitle;
                _cachedStrikeAngleDeg = result.TailStrikeAngleDeg;
                _cachedTailAftDist = result.TailAftDistance;
                _cachedTailHeight = result.TailHeightAboveRunway;
            }

            return result;
        }

        private static Transform ResolvePrimaryWheelHub(ModuleWheelBase wb, Part part)
        {
            if (wb.wheelTransform != null)
                return wb.wheelTransform;

            if (!string.IsNullOrEmpty(wb.wheelTransformName))
            {
                Transform t = part.FindModelTransform(wb.wheelTransformName);
                if (t != null) return t;
            }

            if (wb.wheelColliderHost != null)
                return wb.wheelColliderHost;

            if (!string.IsNullOrEmpty(wb.wheelColliderTransformName))
            {
                Transform t = part.FindModelTransform(wb.wheelColliderTransformName);
                if (t != null) return t;
            }

            return part.transform;
        }

        private static float ResolveWheelRadius(ModuleWheelBase wb, Part part)
        {
            float r = wb.radius * Mathf.Max(0.01f, part.rescaleFactor);
            if (r > 0.02f)
                return r;

            // Fallback: inspect visual mesh bounds of the wheel transform
            Transform hub = ResolvePrimaryWheelHub(wb, part);
            if (hub != null)
            {
                MeshRenderer mr = hub.GetComponentInChildren<MeshRenderer>();
                if (mr != null)
                {
                    float ext = Mathf.Max(mr.bounds.extents.y, Mathf.Max(mr.bounds.extents.x, mr.bounds.extents.z));
                    if (ext > 0.02f) return ext;
                }
            }

            return 0.25f;
        }

        private static int ComputeGeometryFingerprint(
            List<Part> parts,
            Vector3 pivotCenter,
            Vector3 runwayAft,
            Vector3 runwayUp)
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 31 + parts.Count;
                hash = hash * 31 + QuantizeVec(pivotCenter);
                hash = hash * 31 + QuantizeVec(runwayAft * 10f);
                hash = hash * 31 + QuantizeVec(runwayUp * 10f);

                for (int i = 0; i < parts.Count; i++)
                {
                    Part p = parts[i];
                    if (p == null) continue;
                    hash = hash * 31 + p.GetInstanceID();
                    hash = hash * 31 + QuantizeVec(p.transform.position);
                    hash = hash * 31 + QuantizeVec(p.transform.forward * 10f);
                    hash = hash * 31 + QuantizeVec(p.transform.up * 10f);
                }
                return hash;
            }
        }

        private static int QuantizeVec(Vector3 v)
        {
            unchecked
            {
                int x = Mathf.RoundToInt(v.x * 100f);
                int y = Mathf.RoundToInt(v.y * 100f);
                int z = Mathf.RoundToInt(v.z * 100f);
                return (x * 73856093) ^ (y * 19349663) ^ (z * 83492791);
            }
        }

        private static void ScanTailStrikeGeometry(
            List<Part> parts,
            HashSet<Part> rearWheelParts,
            TailStrikeAnalysis result)
        {
            const float minAftClearanceMeters = 0.15f;

            bool found = false;
            float bestAngleDeg = float.PositiveInfinity;
            Vector3 bestPoint = Vector3.zero;
            float bestAft = 0f;
            float bestHeight = 0f;
            string bestPartTitle = string.Empty;

            Vector3 pivotCenter = result.PivotAxisCenter;
            Vector3 aftDir = result.RunwayAftDir;
            Vector3 upDir = result.RunwayUpDir;

            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p == null || rearWheelParts.Contains(p)) continue;

                string title = p.partInfo != null ? p.partInfo.title : p.name;
                bool sampledAnyMesh = false;

                // Prefer real visual mesh vertices (cached per unique Mesh asset) so swept wings,
                // engine bells, and tapered tail cones have exact contours instead of bloated AABBs.
                var meshFilters = p.FindModelComponents<MeshFilter>();
                if (meshFilters != null && meshFilters.Count > 0)
                {
                    for (int mfIdx = 0; mfIdx < meshFilters.Count; mfIdx++)
                    {
                        MeshFilter mf = meshFilters[mfIdx];
                        if (mf == null || mf.sharedMesh == null) continue;
                        if (!mf.gameObject.activeInHierarchy) continue;

                        MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                        if (mr != null && !mr.enabled) continue;

                        string goName = mf.gameObject.name;
                        if (ShouldSkipVisualObject(goName)) continue;

                        Vector3[] localSamples = GetCachedMeshSampleVertices(mf.sharedMesh);
                        if (localSamples == null || localSamples.Length == 0) continue;

                        sampledAnyMesh = true;
                        Transform tr = mf.transform;
                        Matrix4x4 l2w = tr.localToWorldMatrix;

                        for (int v = 0; v < localSamples.Length; v++)
                        {
                            Vector3 worldPt = l2w.MultiplyPoint3x4(localSamples[v]);
                            EvaluateTailCandidate(
                                worldPt, title, pivotCenter, aftDir, upDir, minAftClearanceMeters,
                                ref found, ref bestAngleDeg, ref bestPoint, ref bestAft, ref bestHeight, ref bestPartTitle);
                        }
                    }
                }

                // Fallback for parts whose meshes are non-readable (e.g., certain AssetBundle parts):
                // test BoxColliders / CapsuleColliders / SphereColliders / Renderer bounds.
                if (!sampledAnyMesh)
                {
                    SamplePartFallbackBounds(
                        p, title, pivotCenter, aftDir, upDir, minAftClearanceMeters,
                        ref found, ref bestAngleDeg, ref bestPoint, ref bestAft, ref bestHeight, ref bestPartTitle);
                }
            }

            result.HasTailStrikePoint = found;
            if (found)
            {
                result.TailStrikePoint = bestPoint;
                result.TailStrikeOrigin = CraftMechanicsCalculator.ProjectPointOntoLine(
                    bestPoint, result.PivotAxisCenter, result.PivotAxisDir);
                result.TailStrikePartTitle = bestPartTitle;
                result.TailStrikeAngleDeg = bestAngleDeg;
                result.TailAftDistance = bestAft;
                result.TailHeightAboveRunway = bestHeight;
            }
        }

        private static bool ShouldSkipVisualObject(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("fairing", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("shroud", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("flag", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("smoke", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("thrustTransform", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static Vector3[] GetCachedMeshSampleVertices(Mesh mesh)
        {
            int id = mesh.GetInstanceID();
            Vector3[] cached;
            if (CachedMeshSamples.TryGetValue(id, out cached))
                return cached;

            if (!mesh.isReadable)
            {
                CachedMeshSamples[id] = null;
                return null;
            }

            Vector3[] allVerts = mesh.vertices;
            if (allVerts == null || allVerts.Length == 0)
            {
                CachedMeshSamples[id] = null;
                return null;
            }

            // If small mesh, keep all vertices directly; if large, keep 26 extremal directions + uniform stride
            const int maxDirectVerts = 256;
            if (allVerts.Length <= maxDirectVerts)
            {
                CachedMeshSamples[id] = allVerts;
                return allVerts;
            }

            var selected = new List<Vector3>(maxDirectVerts + 32);

            // Always preserve exact extreme points along all 26 axis/diagonal directions (±1, ±1, ±1)
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        if (dx == 0 && dy == 0 && dz == 0) continue;
                        Vector3 dir = new Vector3(dx, dy, dz);
                        float maxDot = float.NegativeInfinity;
                        int bestIdx = 0;
                        for (int i = 0; i < allVerts.Length; i++)
                        {
                            float d = Vector3.Dot(allVerts[i], dir);
                            if (d > maxDot)
                            {
                                maxDot = d;
                                bestIdx = i;
                            }
                        }
                        selected.Add(allVerts[bestIdx]);
                    }
                }
            }

            int stride = Mathf.Max(1, allVerts.Length / 192);
            for (int i = 0; i < allVerts.Length; i += stride)
            {
                selected.Add(allVerts[i]);
            }

            Vector3[] arr = selected.ToArray();
            CachedMeshSamples[id] = arr;
            return arr;
        }

        private static void SamplePartFallbackBounds(
            Part part,
            string title,
            Vector3 pivotCenter,
            Vector3 aftDir,
            Vector3 upDir,
            float minAftMeters,
            ref bool found,
            ref float bestAngleDeg,
            ref Vector3 bestPoint,
            ref float bestAft,
            ref float bestHeight,
            ref string bestPartTitle)
        {
            var colliders = part.GetComponentsInChildren<Collider>(false);
            bool usedCollider = false;

            if (colliders != null)
            {
                for (int i = 0; i < colliders.Length; i++)
                {
                    Collider col = colliders[i];
                    if (col == null || !col.enabled || col.isTrigger) continue;

                    if (col is BoxCollider box)
                    {
                        usedCollider = true;
                        Vector3 c = box.center;
                        Vector3 e = box.size * 0.5f;
                        Matrix4x4 l2w = box.transform.localToWorldMatrix;
                        for (int sx = -1; sx <= 1; sx += 2)
                        for (int sy = -1; sy <= 1; sy += 2)
                        for (int sz = -1; sz <= 1; sz += 2)
                        {
                            Vector3 pt = l2w.MultiplyPoint3x4(c + new Vector3(e.x * sx, e.y * sy, e.z * sz));
                            EvaluateTailCandidate(
                                pt, title, pivotCenter, aftDir, upDir, minAftMeters,
                                ref found, ref bestAngleDeg, ref bestPoint, ref bestAft, ref bestHeight, ref bestPartTitle);
                        }
                    }
                    else
                    {
                        usedCollider = true;
                        SampleWorldBoundsCorners(
                            col.bounds, title, pivotCenter, aftDir, upDir, minAftMeters,
                            ref found, ref bestAngleDeg, ref bestPoint, ref bestAft, ref bestHeight, ref bestPartTitle);
                    }
                }
            }

            if (!usedCollider)
            {
                Bounds[] rBounds = PartGeometryUtil.GetPartRendererBounds(part);
                if (rBounds != null)
                {
                    for (int i = 0; i < rBounds.Length; i++)
                    {
                        SampleWorldBoundsCorners(
                            rBounds[i], title, pivotCenter, aftDir, upDir, minAftMeters,
                            ref found, ref bestAngleDeg, ref bestPoint, ref bestAft, ref bestHeight, ref bestPartTitle);
                    }
                }
            }
        }

        private static void SampleWorldBoundsCorners(
            Bounds b,
            string title,
            Vector3 pivotCenter,
            Vector3 aftDir,
            Vector3 upDir,
            float minAftMeters,
            ref bool found,
            ref float bestAngleDeg,
            ref Vector3 bestPoint,
            ref float bestAft,
            ref float bestHeight,
            ref string bestPartTitle)
        {
            Vector3 c = b.center;
            Vector3 e = b.extents;
            for (int sx = -1; sx <= 1; sx += 2)
            for (int sy = -1; sy <= 1; sy += 2)
            for (int sz = -1; sz <= 1; sz += 2)
            {
                Vector3 pt = c + new Vector3(e.x * sx, e.y * sy, e.z * sz);
                EvaluateTailCandidate(
                    pt, title, pivotCenter, aftDir, upDir, minAftMeters,
                    ref found, ref bestAngleDeg, ref bestPoint, ref bestAft, ref bestHeight, ref bestPartTitle);
            }
        }

        private static void EvaluateTailCandidate(
            Vector3 worldPoint,
            string partTitle,
            Vector3 pivotCenter,
            Vector3 aftDir,
            Vector3 upDir,
            float minAftMeters,
            ref bool found,
            ref float bestAngleDeg,
            ref Vector3 bestPoint,
            ref float bestAft,
            ref float bestHeight,
            ref string bestPartTitle)
        {
            Vector3 rel = worldPoint - pivotCenter;
            float xAft = Vector3.Dot(rel, aftDir);
            if (xAft <= minAftMeters)
                return;

            float h = Vector3.Dot(rel, upDir);
            float angleDeg = h <= 0f ? 0f : Mathf.Atan2(h, xAft) * Mathf.Rad2Deg;

            // Tie-break at 0 deg by choosing the most-negative height (lowest scraping point)
            if (!found || angleDeg < bestAngleDeg - 1e-4f ||
                (angleDeg <= 1e-4f && bestAngleDeg <= 1e-4f && h < bestHeight))
            {
                found = true;
                bestAngleDeg = angleDeg;
                bestPoint = worldPoint;
                bestAft = xAft;
                bestHeight = h;
                bestPartTitle = partTitle;
            }
        }

        private struct RawWheelHub
        {
            public Part Part;
            public string Title;
            public Vector3 HubPos;
            public float Radius;
            public bool IsRetracted;
        }
    }
}
