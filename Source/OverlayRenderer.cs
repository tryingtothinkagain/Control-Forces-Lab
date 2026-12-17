using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ControlForcesLab
{
    public sealed class OverlaySettings
    {
        public bool Enabled = true;
        public DisplayMode Mode = DisplayMode.CoMTorque;
        public AxisFilter Filter = AxisFilter.All;
        public float InputSign = 1f;          // +1 = Pitch Up / Yaw Right / Roll Right, -1 = Inverted
        public float ReferenceSpeedMs = 100f; // m/s Kerbin sea level

        public bool ShowLeverLines = true;
        public bool ShowNetTranslation = true;
        public bool ShowInstantaneousPivot = true;
        public bool Show3DLabels = true;
        public bool ShowLeverLengthLabels = false;
        public bool ShowXRayThroughCraft = true;
        public bool IncludeInducedDrag = false;
        public float ArrowScale = 1.0f;
    }

    /// <summary>
    /// Renders crisp 3D shaded force arrows, subtle dashed lever-arm lines, bold double-headed
    /// net translation force vectors, rear-wheel pivot axis fulcrums, and tail-strike angle arcs
    /// directly inside the KSP VAB/SPH editor camera.
    /// </summary>
    public sealed class OverlayRenderer
    {
        private Material _matFront;
        private Material _matXRay;
        private bool _supportsDualZTest;

        private readonly List<WorldLabel> _labels = new List<WorldLabel>();
        private GUIStyle _labelStyle;
        private Texture2D _labelBgTex;

        private struct WorldLabel
        {
            public Vector3 WorldPos;
            public string Text;
            public Color AccentColor;
        }

        public void EnsureMaterials()
        {
            if (_matFront != null) return;

            Shader shader = Shader.Find("Hidden/Internal-Colored");
            if (shader != null)
            {
                _supportsDualZTest = true;
                _matFront = CreateColoredMaterial(shader, CompareFunction.LessEqual);
                _matXRay = CreateColoredMaterial(shader, CompareFunction.Greater);
            }
            else
            {
                _supportsDualZTest = false;
                Shader fallback = Shader.Find("Sprites/Default")
                    ?? Shader.Find("Legacy Shaders/Particles/Alpha Blended")
                    ?? Shader.Find("KSP/Particles/Alpha Blended")
                    ?? Shader.Find("KSP/Unlit");
                if (fallback != null)
                {
                    _matFront = new Material(fallback) { hideFlags = HideFlags.HideAndDontSave };
                    _matXRay = _matFront;
                }
            }
        }

        private static Material CreateColoredMaterial(Shader shader, CompareFunction zTest)
        {
            var mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            mat.SetInt("_Cull", (int)CullMode.Off);
            mat.SetInt("_ZWrite", 0);
            mat.SetInt("_ZTest", (int)zTest);
            return mat;
        }

        public void Dispose()
        {
            if (_matFront != null)
            {
                Object.Destroy(_matFront);
                _matFront = null;
            }
            if (_matXRay != null && _matXRay != _matFront)
            {
                Object.Destroy(_matXRay);
                _matXRay = null;
            }
            if (_labelBgTex != null)
            {
                Object.Destroy(_labelBgTex);
                _labelBgTex = null;
            }
        }

        public static Camera GetEditorCamera()
        {
            if (EditorLogic.fetch != null && EditorLogic.fetch.editorCamera != null)
                return EditorLogic.fetch.editorCamera;
            return Camera.main;
        }

        public void Render3D(VesselMechanicsSnapshot snapshot, OverlaySettings settings)
        {
            if (snapshot == null || !snapshot.Valid || settings == null || !settings.Enabled)
                return;

            Camera editorCam = GetEditorCamera();
            if (editorCam == null || Camera.current != editorCam)
                return;

            EnsureMaterials();
            if (_matFront == null) return;

            _labels.Clear();

            // Determine visual force scaling reference across displayed surfaces so relative arrow lengths are truthful
            float refForceScale = ComputeReferenceForceMagnitude(snapshot, settings);

            GL.PushMatrix();
            GL.MultMatrix(Matrix4x4.identity);

            if (settings.ShowXRayThroughCraft && _supportsDualZTest && _matXRay != null)
            {
                // Pass 1: softly visible through the hull/wings so internal lever arms and axes stay legible
                _matXRay.SetPass(0);
                DrawScene(snapshot, settings, editorCam, refForceScale, 0.28f, collectLabels: false);
            }

            // Pass 2: crisp foreground rendering
            _matFront.SetPass(0);
            DrawScene(snapshot, settings, editorCam, refForceScale, 1.0f, collectLabels: true);

            GL.PopMatrix();
        }

        public void DrawProjectedLabels(OverlaySettings settings, Rect hudWindowRect)
        {
            if (settings == null || !settings.Enabled || !settings.Show3DLabels || _labels.Count == 0)
                return;

            Camera cam = GetEditorCamera();
            if (cam == null) return;

            EnsureLabelStyle();

            for (int i = 0; i < _labels.Count; i++)
            {
                WorldLabel lbl = _labels[i];
                Vector3 sp = cam.WorldToScreenPoint(lbl.WorldPos);
                if (sp.z <= 0.05f) continue;

                float guiX = sp.x;
                float guiY = Screen.height - sp.y;

                // Avoid overlapping KSP's left part catalog panel (~260px) or top bar (~45px)
                if (guiX < 265f || guiX > Screen.width - 20f || guiY < 48f || guiY > Screen.height - 20f)
                    continue;

                GUIContent content = new GUIContent(lbl.Text);
                Vector2 sz = _labelStyle.CalcSize(content);
                Rect rect = new Rect(guiX - sz.x * 0.5f, guiY - sz.y * 0.5f, sz.x, sz.y);

                // Avoid cluttering on top of our own HUD window
                if (hudWindowRect.width > 0f && hudWindowRect.Overlaps(rect))
                    continue;

                Color prevContent = GUI.contentColor;
                Color prevColor = GUI.color;

                // Subtle colored accent bar on left edge of badge
                GUI.color = Color.white;
                GUI.Box(rect, GUIContent.none, _labelStyle);

                GUI.color = new Color(lbl.AccentColor.r, lbl.AccentColor.g, lbl.AccentColor.b, 0.95f);
                GUI.DrawTexture(new Rect(rect.x, rect.y + 2f, 3f, rect.height - 4f), Texture2D.whiteTexture);

                GUI.color = Color.white;
                GUI.contentColor = new Color(0.96f, 0.98f, 1.0f, 0.98f);
                GUI.Label(new Rect(rect.x + 3f, rect.y, rect.width - 3f, rect.height), content, _labelStyle);

                GUI.contentColor = prevContent;
                GUI.color = prevColor;
            }
        }

        private void EnsureLabelStyle()
        {
            if (_labelStyle != null && _labelBgTex != null) return;

            _labelBgTex = new Texture2D(1, 1, TextureFormat.ARGB32, false);
            _labelBgTex.SetPixel(0, 0, new Color(0.05f, 0.07f, 0.11f, 0.88f));
            _labelBgTex.Apply();

            _labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                padding = new RectOffset(9, 8, 4, 4),
                wordWrap = false
            };
            _labelStyle.normal.background = _labelBgTex;
            _labelStyle.normal.textColor = Color.white;
        }

        private static bool ShouldShowAxis(ControlAxis axis, AxisFilter filter)
        {
            switch (filter)
            {
                case AxisFilter.All: return true;
                case AxisFilter.Pitch: return axis == ControlAxis.Pitch;
                case AxisFilter.Yaw: return axis == ControlAxis.Yaw;
                case AxisFilter.Roll: return axis == ControlAxis.Roll;
                default: return true;
            }
        }

        private static float ComputeReferenceForceMagnitude(VesselMechanicsSnapshot snapshot, OverlaySettings settings)
        {
            float maxForce = 0f;
            for (int i = 0; i < snapshot.Surfaces.Count; i++)
            {
                SurfaceForceSample s = snapshot.Surfaces[i];
                for (int a = 0; a < 3; a++)
                {
                    ControlAxis axis = (ControlAxis)a;
                    if (!ShouldShowAxis(axis, settings.Filter) || !s.IsEnabled(axis)) continue;
                    float mag = s.GetForce(axis).magnitude;
                    if (mag > maxForce) maxForce = mag;
                }
            }
            return Mathf.Max(2.0f, maxForce);
        }

        private static float ComputeArrowLength(float forceMag, float refMaxForce, float userScale, bool isNetArrow)
        {
            float ratio = Mathf.Clamp(forceMag / Mathf.Max(0.5f, refMaxForce), 0f, isNetArrow ? 2.5f : 1.5f);
            // Blend linear & slightly sublinear so small forces stay clearly visible while big forces stay clearly longer
            float baseLen = isNetArrow
                ? (0.75f + 1.55f * Mathf.Pow(ratio, 0.78f))
                : (0.45f + 1.55f * Mathf.Pow(ratio, 0.75f));
            return Mathf.Clamp(baseLen * Mathf.Clamp(userScale, 0.35f, 2.5f), 0.30f, isNetArrow ? 4.8f : 3.6f);
        }

        private void DrawScene(
            VesselMechanicsSnapshot snapshot,
            OverlaySettings settings,
            Camera cam,
            float refForceScale,
            float alphaMult,
            bool collectLabels)
        {
            GL.Begin(GL.TRIANGLES);

            // 1. Subtle CoM crosshair/ring (always helpful as the craft's balance point)
            DrawCoMMarker(snapshot.CoM, cam, alphaMult);

            // 2. Alt Mode: Rear Landing Wheel Pivot Axis, Weight Lever, and Tail-Strike Angle Geometry
            bool pivotMode = settings.Mode == DisplayMode.RearWheelPivot && snapshot.TailStrike.HasRearPivot;
            if (pivotMode)
            {
                DrawRearWheelPivotAndTailStrike(snapshot, settings, cam, refForceScale, alphaMult, collectLabels);
            }

            // 3. Control surface individual force arrows + subtle lever-arm lines
            DrawControlSurfaceVectors(snapshot, settings, cam, refForceScale, alphaMult, collectLabels);

            // 4. Net Translation Force arrow(s) anchored at CoM when forces combine into non-zero linear translation
            if (settings.ShowNetTranslation)
            {
                DrawNetTranslationForces(snapshot, settings, cam, refForceScale, alphaMult, collectLabels);
            }

            // 5. Instantaneous Pivot (Center of Zero Acceleration) marker(s) in free-flight CoM mode
            if (!pivotMode && settings.ShowInstantaneousPivot)
            {
                DrawInstantaneousPivots(snapshot, settings, cam, alphaMult, collectLabels);
            }

            GL.End();
        }

        private void DrawCoMMarker(Vector3 coM, Camera cam, float alphaMult)
        {
            float dist = Vector3.Distance(cam.transform.position, coM);
            float r = Mathf.Clamp(dist * 0.014f, 0.08f, 0.42f);
            float lineW = Mathf.Clamp(dist * 0.0022f, 0.008f, 0.045f);
            Color c = WithAlpha(LabColors.CoMMarker, LabColors.CoMMarker.a * alphaMult);

            DrawRibbonLine(coM - Vector3.right * r, coM + Vector3.right * r, lineW, c, cam);
            DrawRibbonLine(coM - Vector3.up * r, coM + Vector3.up * r, lineW, c, cam);
            DrawRibbonLine(coM - Vector3.forward * r, coM + Vector3.forward * r, lineW, c, cam);

            DrawCameraFacingRing(coM, r * 0.85f, lineW * 0.9f, 20, c, cam);
        }

        private void DrawControlSurfaceVectors(
            VesselMechanicsSnapshot snapshot,
            OverlaySettings settings,
            Camera cam,
            float refForceScale,
            float alphaMult,
            bool collectLabels)
        {
            const float forceDisplayThreshold = 0.02f;

            for (int i = 0; i < snapshot.Surfaces.Count; i++)
            {
                SurfaceForceSample s = snapshot.Surfaces[i];

                // Collect which axes actually produce a visible force arrow on this control surface
                int activeCount = 0;
                ControlAxis a0 = ControlAxis.Pitch, a1 = ControlAxis.Yaw, a2 = ControlAxis.Roll;

                for (int a = 0; a < 3; a++)
                {
                    ControlAxis axis = (ControlAxis)a;
                    if (!ShouldShowAxis(axis, settings.Filter)) continue;
                    if (!s.IsEnabled(axis)) continue;
                    if (s.GetForce(axis).magnitude < forceDisplayThreshold) continue;

                    if (activeCount == 0) a0 = axis;
                    else if (activeCount == 1) a1 = axis;
                    else a2 = axis;
                    activeCount++;
                }

                if (activeCount == 0)
                    continue;

                // Subtle dashed lever-arm line indicating distance from CoM (or Rear Wheel Pivot Axis)
                if (settings.ShowLeverLines && s.LeverArmLength > 0.05f)
                {
                    float camDist = Vector3.Distance(cam.transform.position, (s.LeverOrigin + s.ApplicationPoint) * 0.5f);
                    float lineW = Mathf.Clamp(camDist * 0.0017f, 0.006f, 0.032f);

                    Color leverCol = settings.Filter == AxisFilter.All
                        ? LabColors.LeverLine
                        : Color.Lerp(LabColors.LeverLine, LabColors.ForAxis(a0), 0.35f);
                    leverCol = WithAlpha(leverCol, leverCol.a * alphaMult);

                    DrawDashedRibbonLine(s.LeverOrigin, s.ApplicationPoint, lineW, 0.16f, 0.13f, leverCol, cam);

                    // Subtle application-point dot
                    DrawCameraFacingDisc(s.ApplicationPoint, lineW * 2.2f, 10, WithAlpha(Color.white, 0.78f * alphaMult), cam);

                    if (collectLabels && settings.ShowLeverLengthLabels)
                    {
                        Vector3 mid = Vector3.Lerp(s.LeverOrigin, s.ApplicationPoint, 0.55f);
                        _labels.Add(new WorldLabel
                        {
                            WorldPos = mid,
                            Text = $"r = {s.LeverArmLength:F1} m",
                            AccentColor = leverCol
                        });
                    }
                }

                // Draw each active control axis force arrow for this surface
                for (int k = 0; k < activeCount; k++)
                {
                    ControlAxis axis = k == 0 ? a0 : (k == 1 ? a1 : a2);
                    Vector3 force = s.GetForce(axis);
                    float mag = force.magnitude;
                    Vector3 dir = force / mag;

                    // Offset side-by-side slightly along the hinge axis if multiple axes act on one surface in All mode
                    Vector3 origin = s.ApplicationPoint;
                    if (activeCount > 1 && s.HingeAxisWorld.sqrMagnitude > 0.5f)
                    {
                        float offsetIndex = k - (activeCount - 1) * 0.5f;
                        origin += s.HingeAxisWorld * (offsetIndex * 0.11f);
                    }

                    float arrowLen = ComputeArrowLength(mag, refForceScale, settings.ArrowScale, isNetArrow: false);
                    float camDist = Vector3.Distance(cam.transform.position, origin);
                    float shaftRadius = Mathf.Clamp(camDist * 0.0042f, 0.018f, 0.075f);

                    Color col = WithAlpha(LabColors.ForAxis(axis), LabColors.ForAxis(axis).a * alphaMult);
                    Draw3DArrow(origin, dir, arrowLen, shaftRadius, col, doubleHead: false);
                }
            }
        }

        private void DrawNetTranslationForces(
            VesselMechanicsSnapshot snapshot,
            OverlaySettings settings,
            Camera cam,
            float refForceScale,
            float alphaMult,
            bool collectLabels)
        {
            for (int a = 0; a < 3; a++)
            {
                ControlAxis axis = (ControlAxis)a;
                if (!ShouldShowAxis(axis, settings.Filter)) continue;

                AxisAggregate agg = snapshot.GetAggregate(axis);
                if (!agg.HasSignificantNetTranslation) continue;

                Vector3 netF = agg.NetTranslationForce;
                float mag = netF.magnitude;
                Vector3 dir = netF / mag;

                float arrowLen = ComputeArrowLength(mag, refForceScale, settings.ArrowScale, isNetArrow: true);
                float camDist = Vector3.Distance(cam.transform.position, snapshot.CoM);
                float shaftRadius = Mathf.Clamp(camDist * 0.0062f, 0.028f, 0.11f);

                // Distinct bright tint + gold collar ring + double-cone head to distinguish from individual forces
                Color baseAxis = LabColors.ForAxis(axis);
                Color netColor = Color.Lerp(baseAxis, LabColors.NetHighlight, 0.28f);
                netColor = WithAlpha(netColor, 0.98f * alphaMult);

                Draw3DArrow(snapshot.CoM, dir, arrowLen, shaftRadius, netColor, doubleHead: true);

                // Collar ring around arrow base near CoM
                DrawRing3D(snapshot.CoM + dir * (shaftRadius * 2.2f), dir, shaftRadius * 2.6f, shaftRadius * 0.55f, 18,
                    WithAlpha(LabColors.NetHighlight, 0.92f * alphaMult));

                if (collectLabels)
                {
                    string surfWord = agg.ContributingSurfaces == 1 ? "surf" : "surfs";
                    string dragTag = settings.IncludeInducedDrag ? " (incl. drag)" : string.Empty;
                    _labels.Add(new WorldLabel
                    {
                        WorldPos = snapshot.CoM + dir * (arrowLen + shaftRadius * 4.5f),
                        Text = $"Net Trans. Force ({LabColors.AxisName(axis)}){dragTag}\n{mag:F1} kN from {agg.ContributingSurfaces} {surfWord}",
                        AccentColor = baseAxis
                    });
                }
            }
        }

        private void DrawInstantaneousPivots(
            VesselMechanicsSnapshot snapshot,
            OverlaySettings settings,
            Camera cam,
            float alphaMult,
            bool collectLabels)
        {
            const float maxVisualDistance = 15f;

            for (int a = 0; a < 3; a++)
            {
                ControlAxis axis = (ControlAxis)a;
                if (!ShouldShowAxis(axis, settings.Filter)) continue;

                AxisAggregate agg = snapshot.GetAggregate(axis);
                if (!agg.HasInstantaneousPivot) continue;

                Color axisCol = LabColors.ForAxis(axis);
                Color pinCol = Color.Lerp(axisCol, Color.white, 0.35f);
                Color drawCol = WithAlpha(pinCol, 0.96f * alphaMult);
                Color ringCol = WithAlpha(axisCol, 0.92f * alphaMult);

                float dist = agg.InstantaneousPivotDistance;
                Vector3 axisDir = agg.RotationAxisWorld.sqrMagnitude > 0.5f
                    ? agg.RotationAxisWorld.normalized
                    : Vector3.right;

                if (dist < 0.04f)
                {
                    // Pure couple: instantaneous pivot coincides with the Center of Mass
                    float camDistCoM = Vector3.Distance(cam.transform.position, snapshot.CoM);
                    float r = Mathf.Clamp(camDistCoM * 0.020f, 0.13f, 0.55f);
                    float thick = Mathf.Clamp(camDistCoM * 0.0022f, 0.008f, 0.04f);

                    DrawRing3D(snapshot.CoM, axisDir, r, thick, 24, ringCol);

                    if (collectLabels && settings.Filter != AxisFilter.All)
                    {
                        _labels.Add(new WorldLabel
                        {
                            WorldPos = snapshot.CoM + Vector3.up * (r + 0.25f),
                            Text = $"{LabColors.AxisName(axis)} Pivot: At CoM\n(Pure Couple)",
                            AccentColor = axisCol
                        });
                    }
                    continue;
                }

                bool clamped = dist > maxVisualDistance;
                Vector3 clampedOffset = clamped
                    ? agg.InstantaneousPivotOffset.normalized * maxVisualDistance
                    : agg.InstantaneousPivotOffset;
                Vector3 pivotPos = snapshot.CoM + clampedOffset;

                float camDist = Vector3.Distance(cam.transform.position, pivotPos);
                float lineW = Mathf.Clamp(camDist * 0.0022f, 0.009f, 0.042f);
                float pinRadius = Mathf.Clamp(camDist * 0.0030f, 0.014f, 0.055f);
                float pinHalfLen = Mathf.Clamp(camDist * 0.030f, 0.22f, 0.85f);
                float outerRingR = Mathf.Clamp(camDist * 0.017f, 0.11f, 0.44f);

                // Dashed shift line from CoM to the shifted instantaneous pivot
                DrawDashedRibbonLine(
                    snapshot.CoM,
                    pivotPos,
                    lineW,
                    0.14f,
                    0.10f,
                    WithAlpha(axisCol, 0.72f * alphaMult),
                    cam);

                // 3D hinge pin along the rotation axis + concentric bullseye rings at the pivot point
                Vector3 pinA = pivotPos - axisDir * pinHalfLen;
                Vector3 pinB = pivotPos + axisDir * pinHalfLen;
                Draw3DCylinder(pinA, pinB, pinRadius, 8, drawCol);
                DrawCameraFacingDisc(pinA, pinRadius * 1.7f, 10, drawCol, cam);
                DrawCameraFacingDisc(pinB, pinRadius * 1.7f, 10, drawCol, cam);

                DrawRing3D(pivotPos, axisDir, outerRingR, lineW * 0.95f, 22, ringCol);
                DrawRing3D(pivotPos, axisDir, outerRingR * 0.52f, lineW * 0.75f, 18, drawCol);

                if (collectLabels)
                {
                    float fwdProj = Vector3.Dot(agg.InstantaneousPivotOffset, snapshot.NoseDir);
                    string dirDesc;
                    if (Mathf.Abs(fwdProj) > 0.7f * dist)
                        dirDesc = fwdProj >= 0f ? "fwd of CoM" : "aft of CoM";
                    else
                        dirDesc = "from CoM";

                    string distText = clamped
                        ? $">{maxVisualDistance:F0} m {dirDesc} (mostly trans.)"
                        : $"{dist:F2} m {dirDesc}";

                    // Offset label cleanly along the pivot pin so it stays separated from CoM arrows
                    Vector3 labelPos = pivotPos + axisDir * (pinHalfLen + outerRingR * 0.5f);
                    _labels.Add(new WorldLabel
                    {
                        WorldPos = labelPos,
                        Text = $"{LabColors.AxisName(axis)} Pivot\n{distText}",
                        AccentColor = axisCol
                    });
                }
            }
        }

        private void DrawRearWheelPivotAndTailStrike(
            VesselMechanicsSnapshot snapshot,
            OverlaySettings settings,
            Camera cam,
            float refForceScale,
            float alphaMult,
            bool collectLabels)
        {
            TailStrikeAnalysis ts = snapshot.TailStrike;
            float camDistAxis = Vector3.Distance(cam.transform.position, ts.PivotAxisCenter);
            float axisRadius = Mathf.Clamp(camDistAxis * 0.0038f, 0.018f, 0.075f);
            float thinLineW = Mathf.Clamp(camDistAxis * 0.0020f, 0.008f, 0.038f);

            Color axisCol = WithAlpha(LabColors.WheelAxis, LabColors.WheelAxis.a * alphaMult);
            Color ringCol = WithAlpha(LabColors.WheelRing, LabColors.WheelRing.a * alphaMult);

            // 1. Rear wheel pivot axis bar (the horizontal fulcrum line across the rear wheel ground contacts)
            Draw3DCylinder(ts.PivotAxisStart, ts.PivotAxisEnd, axisRadius, 8, axisCol);
            DrawCameraFacingDisc(ts.PivotAxisStart, axisRadius * 1.8f, 10, axisCol, cam);
            DrawCameraFacingDisc(ts.PivotAxisEnd, axisRadius * 1.8f, 10, axisCol, cam);

            if (collectLabels)
            {
                _labels.Add(new WorldLabel
                {
                    WorldPos = ts.PivotAxisEnd + ts.PivotAxisDir * 0.25f,
                    Text = "Rear Wheel Pivot Axis",
                    AccentColor = LabColors.WheelAxis
                });
            }

            // 2. Ground-contact rings & fulcrum wedges under each wheel
            for (int i = 0; i < ts.AllWheels.Count; i++)
            {
                WheelContactInfo w = ts.AllWheels[i];
                Color wc = w.IsRearPivotWheel ? axisCol : WithAlpha(ringCol, 0.45f * alphaMult);
                float ringR = Mathf.Clamp(w.Radius * 0.9f, 0.14f, 0.45f);

                DrawRing3D(w.ContactPoint, ts.RunwayUpDir, ringR, thinLineW * 0.9f, 18, wc);

                if (w.IsRearPivotWheel)
                {
                    // Classic physics textbook fulcrum triangle pointing up to the ground contact point
                    DrawFulcrumTriangle(w.ContactPoint, ts.RunwayAftDir, ts.RunwayUpDir, ringR * 1.15f, axisCol);
                }
            }

            // 3. Weight (m*g) force arrow at CoM and lever-arm line from Rear Wheel Pivot Axis to CoM
            Vector3 gravityDir = -ts.RunwayUpDir;
            float weightArrowLen = Mathf.Clamp(1.35f * settings.ArrowScale, 0.65f, 2.8f);
            float weightShaftR = Mathf.Clamp(camDistAxis * 0.0048f, 0.022f, 0.085f);
            Color weightCol = WithAlpha(LabColors.WeightForce, LabColors.WeightForce.a * alphaMult);

            Draw3DArrow(snapshot.CoM, gravityDir, weightArrowLen, weightShaftR, weightCol, doubleHead: false);

            // Lever arm from Rear Wheel Axis to CoM + horizontal arm along runway
            Vector3 comGroundDrop = ts.CoMProjectionOnAxis - ts.RunwayAftDir * ts.CoMFwdOfPivot;
            DrawDashedRibbonLine(ts.CoMProjectionOnAxis, snapshot.CoM, thinLineW * 1.1f, 0.16f, 0.12f,
                WithAlpha(LabColors.WeightForce, 0.65f * alphaMult), cam);
            DrawRibbonLine(ts.CoMProjectionOnAxis, comGroundDrop, thinLineW * 1.25f,
                WithAlpha(LabColors.WeightForce, 0.85f * alphaMult), cam);
            DrawDashedRibbonLine(comGroundDrop, snapshot.CoM, thinLineW * 0.75f, 0.12f, 0.12f,
                WithAlpha(LabColors.WeightForce, 0.35f * alphaMult), cam);

            if (collectLabels)
            {
                _labels.Add(new WorldLabel
                {
                    WorldPos = snapshot.CoM + gravityDir * (weightArrowLen + weightShaftR * 3.5f),
                    Text = $"Weight: {ts.GravityForceKN:F1} kN (arm {ts.CoMFwdOfPivot:F2} m)",
                    AccentColor = LabColors.WeightForce
                });
            }

            // 4. Tail-Strike Angle Line, Runway Reference Ray, Clearance Drop, and Shaded Angle Sector
            if (ts.HasTailStrikePoint)
            {
                Color strikeBase = LabColors.ForTailStrikeAngle(ts.TailStrikeAngleDeg);
                Color strikeCol = WithAlpha(strikeBase, 0.96f * alphaMult);
                Color runwayCol = WithAlpha(LabColors.RunwayLine, LabColors.RunwayLine.a * alphaMult);

                Vector3 origin = ts.TailStrikeOrigin;
                Vector3 strikePt = ts.TailStrikePoint;

                // Runway horizontal reference ray extending aft past the tail-strike point
                float runwayRayLen = Mathf.Max(ts.TailAftDistance + 1.0f, 2.0f);
                Vector3 runwayEnd = origin + ts.RunwayAftDir * runwayRayLen;
                DrawDashedRibbonLine(origin, runwayEnd, thinLineW * 1.15f, 0.24f, 0.14f, runwayCol, cam);

                // Direct tail-strike line from rear wheel ground contact axis to the limiting tail point
                DrawRibbonLine(origin, strikePt, thinLineW * 1.65f, strikeCol, cam);
                DrawCameraFacingDisc(origin, thinLineW * 2.8f, 12, strikeCol, cam);
                DrawCameraFacingRing(strikePt, Mathf.Clamp(camDistAxis * 0.012f, 0.08f, 0.30f), thinLineW * 1.2f, 16, strikeCol, cam);

                // Subtle vertical clearance drop line from tail point down to the runway plane
                Vector3 strikeGroundFoot = origin + ts.RunwayAftDir * ts.TailAftDistance;
                DrawDashedRibbonLine(strikeGroundFoot, strikePt, thinLineW * 0.85f, 0.12f, 0.12f,
                    WithAlpha(strikeBase, 0.45f * alphaMult), cam);

                // Translucent angle sector & crisp outer arc showing the exact tail-strike pitch angle
                if (ts.TailStrikeAngleDeg > 0.25f)
                {
                    float arcRadius = Mathf.Clamp(ts.TailAftDistance * 0.40f, 0.65f, 2.6f);
                    DrawAngleSector(
                        origin,
                        ts.RunwayAftDir,
                        ts.RunwayUpDir,
                        ts.TailStrikeAngleDeg,
                        arcRadius,
                        thinLineW * 1.25f,
                        strikeBase,
                        alphaMult,
                        cam);

                    if (collectLabels)
                    {
                        float halfRad = ts.TailStrikeAngleDeg * 0.5f * Mathf.Deg2Rad;
                        Vector3 arcMidDir = (ts.RunwayAftDir * Mathf.Cos(halfRad) + ts.RunwayUpDir * Mathf.Sin(halfRad)).normalized;
                        Vector3 labelPos = origin + arcMidDir * (arcRadius + 0.45f);
                        string shortPart = ShortenPartTitle(ts.TailStrikePartTitle, 22);
                        _labels.Add(new WorldLabel
                        {
                            WorldPos = labelPos,
                            Text = $"Tail Strike: {ts.TailStrikeAngleDeg:F1}\u00B0\n{shortPart}",
                            AccentColor = strikeBase
                        });
                    }
                }
                else if (collectLabels)
                {
                    _labels.Add(new WorldLabel
                    {
                        WorldPos = strikePt + ts.RunwayUpDir * 0.35f,
                        Text = $"GROUND STRIKE! 0.0\u00B0\n{ShortenPartTitle(ts.TailStrikePartTitle, 22)}",
                        AccentColor = LabColors.TailStrikeDanger
                    });
                }
            }
        }

        private static string ShortenPartTitle(string title, int maxLen)
        {
            if (string.IsNullOrEmpty(title)) return "Tail";
            if (title.Length <= maxLen) return title;
            return title.Substring(0, maxLen - 1) + "\u2026";
        }

        // ---------------------------------------------------------------------
        // Low-level 3D GL.TRIANGLES geometry helpers (zero per-frame allocations)
        // ---------------------------------------------------------------------

        private static void Draw3DArrow(
            Vector3 origin,
            Vector3 dirNormalized,
            float totalLength,
            float shaftRadius,
            Color color,
            bool doubleHead)
        {
            float headLen = Mathf.Clamp(totalLength * (doubleHead ? 0.24f : 0.28f), shaftRadius * 3.0f, totalLength * 0.48f);
            float headRadius = shaftRadius * (doubleHead ? 2.45f : 2.35f);

            if (!doubleHead)
            {
                float shaftLen = Mathf.Max(0.02f, totalLength - headLen);
                Vector3 headBase = origin + dirNormalized * shaftLen;
                Vector3 tip = origin + dirNormalized * totalLength;

                Draw3DCylinder(origin, headBase, shaftRadius, 8, color);
                Draw3DCone(headBase, tip, headRadius, 10, color);
            }
            else
            {
                // Distinct double-chevron arrowhead for Net Translation Force
                float secondHeadLen = headLen * 0.85f;
                float shaftLen = Mathf.Max(0.02f, totalLength - headLen - secondHeadLen * 0.65f);

                Vector3 backHeadBase = origin + dirNormalized * shaftLen;
                Vector3 backHeadTip = backHeadBase + dirNormalized * secondHeadLen;
                Vector3 frontHeadBase = origin + dirNormalized * (totalLength - headLen);
                Vector3 frontTip = origin + dirNormalized * totalLength;

                Draw3DCylinder(origin, backHeadBase, shaftRadius, 8, color);
                Draw3DCone(backHeadBase, backHeadTip, headRadius * 0.92f, 10, WithAlpha(Color.Lerp(color, Color.white, 0.20f), color.a));
                Draw3DCone(frontHeadBase, frontTip, headRadius, 10, color);
            }
        }

        private static void BuildOrthonormalBasis(Vector3 axis, out Vector3 u, out Vector3 v)
        {
            Vector3 refVec = Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right;
            u = Vector3.Cross(axis, refVec).normalized;
            v = Vector3.Cross(axis, u).normalized;
        }

        private static void Draw3DCylinder(Vector3 start, Vector3 end, float radius, int sides, Color baseColor)
        {
            Vector3 delta = end - start;
            float len = delta.magnitude;
            if (len < 1e-5f) return;

            Vector3 axis = delta / len;
            Vector3 u, v;
            BuildOrthonormalBasis(axis, out u, out v);

            float step = Mathf.PI * 2f / sides;
            for (int i = 0; i < sides; i++)
            {
                float a0 = i * step;
                float a1 = (i + 1) * step;

                Vector3 n0 = u * Mathf.Cos(a0) + v * Mathf.Sin(a0);
                Vector3 n1 = u * Mathf.Cos(a1) + v * Mathf.Sin(a1);

                // Subtle facet shading for clear 3D readability
                float shade = 0.82f + 0.18f * Mathf.Cos(a0 - 0.6f);
                GL.Color(new Color(baseColor.r * shade, baseColor.g * shade, baseColor.b * shade, baseColor.a));

                Vector3 p00 = start + n0 * radius;
                Vector3 p01 = start + n1 * radius;
                Vector3 p10 = end + n0 * radius;
                Vector3 p11 = end + n1 * radius;

                GL.Vertex(p00); GL.Vertex(p10); GL.Vertex(p11);
                GL.Vertex(p00); GL.Vertex(p11); GL.Vertex(p01);
            }
        }

        private static void Draw3DCone(Vector3 baseCenter, Vector3 tip, float radius, int sides, Color baseColor)
        {
            Vector3 delta = tip - baseCenter;
            float len = delta.magnitude;
            if (len < 1e-5f) return;

            Vector3 axis = delta / len;
            Vector3 u, v;
            BuildOrthonormalBasis(axis, out u, out v);

            float step = Mathf.PI * 2f / sides;
            for (int i = 0; i < sides; i++)
            {
                float a0 = i * step;
                float a1 = (i + 1) * step;

                Vector3 p0 = baseCenter + (u * Mathf.Cos(a0) + v * Mathf.Sin(a0)) * radius;
                Vector3 p1 = baseCenter + (u * Mathf.Cos(a1) + v * Mathf.Sin(a1)) * radius;

                float shade = 0.86f + 0.18f * Mathf.Cos(a0 - 0.6f);
                Color sideCol = new Color(
                    Mathf.Min(1f, baseColor.r * shade),
                    Mathf.Min(1f, baseColor.g * shade),
                    Mathf.Min(1f, baseColor.b * shade),
                    baseColor.a);

                GL.Color(sideCol);
                GL.Vertex(p0); GL.Vertex(tip); GL.Vertex(p1);

                // Cap base slightly darker
                GL.Color(new Color(baseColor.r * 0.65f, baseColor.g * 0.65f, baseColor.b * 0.65f, baseColor.a));
                GL.Vertex(baseCenter); GL.Vertex(p1); GL.Vertex(p0);
            }
        }

        private static void DrawRibbonLine(Vector3 a, Vector3 b, float halfWidth, Color color, Camera cam)
        {
            Vector3 dir = b - a;
            if (dir.sqrMagnitude < 1e-8f) return;

            Vector3 mid = (a + b) * 0.5f;
            Vector3 toCam = (cam.transform.position - mid).normalized;
            Vector3 side = Vector3.Cross(dir, toCam);
            if (side.sqrMagnitude < 1e-8f)
                side = Vector3.Cross(dir, Vector3.up);
            side = side.normalized * halfWidth;

            GL.Color(color);
            GL.Vertex(a - side);
            GL.Vertex(b - side);
            GL.Vertex(b + side);

            GL.Vertex(a - side);
            GL.Vertex(b + side);
            GL.Vertex(a + side);
        }

        private static void DrawDashedRibbonLine(
            Vector3 start,
            Vector3 end,
            float halfWidth,
            float dashLen,
            float gapLen,
            Color color,
            Camera cam)
        {
            Vector3 delta = end - start;
            float totalLen = delta.magnitude;
            if (totalLen < 1e-4f) return;

            Vector3 dir = delta / totalLen;
            float period = dashLen + gapLen;
            float cursor = 0f;
            int guard = 0;

            while (cursor < totalLen && guard++ < 256)
            {
                float segEnd = Mathf.Min(totalLen, cursor + dashLen);
                DrawRibbonLine(start + dir * cursor, start + dir * segEnd, halfWidth, color, cam);
                cursor += period;
            }
        }

        private static void DrawRing3D(Vector3 center, Vector3 normal, float radius, float thickness, int segments, Color color)
        {
            Vector3 u, v;
            BuildOrthonormalBasis(normal.normalized, out u, out v);

            float innerR = Mathf.Max(0.002f, radius - thickness);
            float outerR = radius + thickness;
            float step = Mathf.PI * 2f / segments;

            GL.Color(color);
            for (int i = 0; i < segments; i++)
            {
                float a0 = i * step;
                float a1 = (i + 1) * step;

                Vector3 d0 = u * Mathf.Cos(a0) + v * Mathf.Sin(a0);
                Vector3 d1 = u * Mathf.Cos(a1) + v * Mathf.Sin(a1);

                Vector3 i0 = center + d0 * innerR;
                Vector3 o0 = center + d0 * outerR;
                Vector3 i1 = center + d1 * innerR;
                Vector3 o1 = center + d1 * outerR;

                GL.Vertex(i0); GL.Vertex(o0); GL.Vertex(o1);
                GL.Vertex(i0); GL.Vertex(o1); GL.Vertex(i1);
            }
        }

        private static void DrawCameraFacingRing(Vector3 center, float radius, float thickness, int segments, Color color, Camera cam)
        {
            Vector3 normal = (cam.transform.position - center).normalized;
            DrawRing3D(center, normal, radius, thickness, segments, color);
        }

        private static void DrawCameraFacingDisc(Vector3 center, float radius, int segments, Color color, Camera cam)
        {
            Vector3 normal = (cam.transform.position - center).normalized;
            Vector3 u, v;
            BuildOrthonormalBasis(normal, out u, out v);

            float step = Mathf.PI * 2f / segments;
            GL.Color(color);
            for (int i = 0; i < segments; i++)
            {
                float a0 = i * step;
                float a1 = (i + 1) * step;
                Vector3 p0 = center + (u * Mathf.Cos(a0) + v * Mathf.Sin(a0)) * radius;
                Vector3 p1 = center + (u * Mathf.Cos(a1) + v * Mathf.Sin(a1)) * radius;

                GL.Vertex(center);
                GL.Vertex(p0);
                GL.Vertex(p1);
            }
        }

        private static void DrawFulcrumTriangle(
            Vector3 apexContactPoint,
            Vector3 runwayAftDir,
            Vector3 runwayUpDir,
            float size,
            Color color)
        {
            Vector3 lateral = Vector3.Cross(runwayUpDir, runwayAftDir).normalized;
            float halfW = size * 0.45f;
            float halfD = size * 0.55f;
            float h = size * 0.85f;

            Vector3 baseCenter = apexContactPoint - runwayUpDir * h;
            Vector3 b0 = baseCenter - runwayAftDir * halfD - lateral * halfW;
            Vector3 b1 = baseCenter + runwayAftDir * halfD - lateral * halfW;
            Vector3 b2 = baseCenter + runwayAftDir * halfD + lateral * halfW;
            Vector3 b3 = baseCenter - runwayAftDir * halfD + lateral * halfW;

            Color frontShade = color;
            Color sideShade = new Color(color.r * 0.78f, color.g * 0.78f, color.b * 0.78f, color.a);

            GL.Color(frontShade);
            GL.Vertex(apexContactPoint); GL.Vertex(b0); GL.Vertex(b1);
            GL.Vertex(apexContactPoint); GL.Vertex(b2); GL.Vertex(b3);

            GL.Color(sideShade);
            GL.Vertex(apexContactPoint); GL.Vertex(b1); GL.Vertex(b2);
            GL.Vertex(apexContactPoint); GL.Vertex(b3); GL.Vertex(b0);

            // Base quad
            GL.Vertex(b0); GL.Vertex(b1); GL.Vertex(b2);
            GL.Vertex(b0); GL.Vertex(b2); GL.Vertex(b3);
        }

        private static void DrawAngleSector(
            Vector3 origin,
            Vector3 startDir,
            Vector3 upDir,
            float angleDeg,
            float radius,
            float arcHalfWidth,
            Color baseColor,
            float alphaMult,
            Camera cam)
        {
            int steps = Mathf.Clamp(Mathf.CeilToInt(angleDeg / 2.5f), 6, 36);
            float totalRad = angleDeg * Mathf.Deg2Rad;

            Color fillCol = WithAlpha(baseColor, 0.22f * alphaMult);
            Color arcCol = WithAlpha(baseColor, 0.96f * alphaMult);

            Vector3 prevPt = origin + startDir * radius;
            for (int i = 1; i <= steps; i++)
            {
                float rad = totalRad * (i / (float)steps);
                Vector3 dir = startDir * Mathf.Cos(rad) + upDir * Mathf.Sin(rad);
                Vector3 curPt = origin + dir * radius;

                // Translucent filled wedge
                GL.Color(fillCol);
                GL.Vertex(origin);
                GL.Vertex(prevPt);
                GL.Vertex(curPt);

                // Crisp outer arc border
                DrawRibbonLine(prevPt, curPt, arcHalfWidth, arcCol, cam);

                prevPt = curPt;
            }
        }

        private static Color WithAlpha(Color c, float a)
        {
            return new Color(c.r, c.g, c.b, Mathf.Clamp01(a));
        }
    }
}
