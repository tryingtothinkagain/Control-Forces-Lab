using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace ControlForcesLab
{
    /// <summary>
    /// Computes Center of Mass, Moment of Inertia tensor diagonal, per-axis control surface forces
    /// (replicating KSP 1.12.5 ModuleControlSurface / ModuleAeroSurface / ModuleLiftingSurface physics),
    /// net translation force, and net torque for the vessel currently in the VAB or SPH.
    /// </summary>
    public static class CraftMechanicsCalculator
    {
        private static readonly FieldInfo BaseTransformField = typeof(ModuleLiftingSurface).GetField(
            "baseTransform", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private static readonly FieldInfo DeflectionDirectionField = typeof(ModuleControlSurface).GetField(
            "deflectionDirection", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private static readonly FieldInfo LiftAttachNodeField = typeof(ModuleLiftingSurface).GetField(
            "attachNode", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        // Cache per-part approximate local bounding box size so Moment of Inertia self-term stays fast
        private static readonly Dictionary<int, Vector3> CachedPartExtents = new Dictionary<int, Vector3>();

        public static void ClearCaches()
        {
            CachedPartExtents.Clear();
        }

        public static List<Part> CollectEditorParts()
        {
            var result = new List<Part>();
            if (EditorLogic.fetch == null || EditorLogic.fetch.ship == null)
                return result;

            var seen = new HashSet<Part>();
            var shipParts = EditorLogic.fetch.ship.parts;
            if (shipParts != null)
            {
                for (int i = 0; i < shipParts.Count; i++)
                {
                    Part p = shipParts[i];
                    if (p != null && seen.Add(p))
                        result.Add(p);
                }
            }

            // Include a part currently being hovered for placement (and its symmetry counterparts),
            // matching KSP's EditorMarker_CoM behavior so students see live feedback while sliding parts.
            Part selected = EditorLogic.SelectedPart;
            if (selected != null && !EditorLogic.fetch.ship.Contains(selected) && selected.potentialParent != null)
            {
                CollectSubtree(selected, seen, result);
                if (selected.symmetryCounterparts != null)
                {
                    for (int i = 0; i < selected.symmetryCounterparts.Count; i++)
                    {
                        CollectSubtree(selected.symmetryCounterparts[i], seen, result);
                    }
                }
            }

            return result;
        }

        private static void CollectSubtree(Part root, HashSet<Part> seen, List<Part> output)
        {
            if (root == null) return;
            if (seen.Add(root))
                output.Add(root);

            if (root.children != null)
            {
                for (int i = 0; i < root.children.Count; i++)
                {
                    CollectSubtree(root.children[i], seen, output);
                }
            }
        }

        public static VesselMechanicsSnapshot Analyze(
            float referenceSpeedMs,
            float inputSign,
            DisplayMode displayMode,
            bool forceRefreshTailGeometry,
            bool includeInducedDrag)
        {
            var snapshot = new VesselMechanicsSnapshot
            {
                ReferenceSpeed = Mathf.Max(1f, referenceSpeedMs),
                InputSign = inputSign >= 0f ? 1f : -1f
            };

            if (EditorLogic.fetch == null || EditorLogic.fetch.ship == null || EditorLogic.RootPart == null)
            {
                snapshot.StatusMessage = "Place a root part to begin analysis.";
                return snapshot;
            }

            List<Part> parts = CollectEditorParts();
            if (parts.Count == 0)
            {
                snapshot.StatusMessage = "No parts in craft.";
                return snapshot;
            }

            Part rootPart = EditorLogic.RootPart;
            Transform refTransform = rootPart.GetReferenceTransform();
            if (refTransform == null)
                refTransform = rootPart.transform;

            snapshot.RefRotation = refTransform.rotation;
            snapshot.NoseDir = refTransform.up.normalized;
            snapshot.RightDir = refTransform.right.normalized;
            snapshot.VentralDir = refTransform.forward.normalized;

            // 1. Center of Mass and Mass distribution (matches EditorMarker_CoM.recurseParts)
            var partMasses = new List<MassElement>(parts.Count);
            Vector3 weightedPos = Vector3.zero;
            float totalMass = 0f;
            int physicalCount = 0;

            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p == null) continue;

                float m = Mathf.Max(0f, p.mass + p.GetResourceMass());
                if (m <= 0f) continue;

                Part host = ResolvePhysicalHost(p);
                Vector3 pos = GetPartWorldCoM(host);
                weightedPos += pos * m;
                totalMass += m;

                bool isPhysical = p.physicalSignificance == Part.PhysicalSignificance.FULL;
                if (isPhysical) physicalCount++;

                partMasses.Add(new MassElement
                {
                    Part = host,
                    Mass = m,
                    WorldPos = pos,
                    UseSelfInertia = isPhysical
                });
            }

            if (totalMass <= 1e-6f)
            {
                snapshot.StatusMessage = "Craft has zero physical mass.";
                return snapshot;
            }

            snapshot.CoM = weightedPos / totalMass;
            snapshot.TotalMassTonnes = totalMass;
            snapshot.PhysicalPartCount = physicalCount;

            // 2. Moment of Inertia about CoM along Pitch (Right), Roll (Nose/Up), Yaw (Ventral/Forward)
            ComputeMomentOfInertia(snapshot, partMasses);

            // 3. Atmospheric reference condition (Kerbin sea level, 100 m altitude, matching EditorMarker_CoL)
            double atmDensity = 1.225;
            double speedOfSound = 340.29;
            try
            {
                if (Planetarium.fetch != null && Planetarium.fetch.Home != null)
                {
                    CelestialBody home = Planetarium.fetch.Home;
                    double refAlt = 100.0;
                    double stP = FlightGlobals.getStaticPressure(refAlt, home);
                    double extT = FlightGlobals.getExternalTemperature(refAlt, home);
                    atmDensity = FlightGlobals.getAtmDensity(stP, extT, home);
                    if (atmDensity <= 0.001) atmDensity = 1.225;
                }
            }
            catch
            {
                atmDensity = 1.225;
            }

            snapshot.ReferenceDensity = atmDensity;
            snapshot.ReferenceDynamicPressurePa = 0.5 * atmDensity * snapshot.ReferenceSpeed * snapshot.ReferenceSpeed;
            float mach = (float)(snapshot.ReferenceSpeed / speedOfSound);

            // 4. Analyze rear landing gear & tail-strike geometry (used in RearWheelPivot mode and status readout)
            snapshot.TailStrike = LandingGearAnalyzer.Analyze(parts, snapshot, forceRefreshTailGeometry);

            // 5. Evaluate every aerodynamic control surface on the vessel
            Vector3 refVel = snapshot.NoseDir * snapshot.ReferenceSpeed;
            bool useWheelPivot = displayMode == DisplayMode.RearWheelPivot && snapshot.TailStrike.HasRearPivot;

            // Accumulators for torque and net translation force
            var aggPitch = snapshot.PitchAggregate;
            var aggYaw = snapshot.YawAggregate;
            var aggRoll = snapshot.RollAggregate;

            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p == null) continue;

                var ctrlModules = p.FindModulesImplementing<ModuleControlSurface>();
                if (ctrlModules == null || ctrlModules.Count == 0) continue;

                for (int mIdx = 0; mIdx < ctrlModules.Count; mIdx++)
                {
                    ModuleControlSurface cs = ctrlModules[mIdx];
                    if (cs == null || cs.displaceVelocity) continue; // Skip helicopter/propeller rotating blades

                    SurfaceForceSample sample = EvaluateControlSurface(
                        cs,
                        snapshot,
                        refVel,
                        snapshot.ReferenceDynamicPressurePa,
                        mach,
                        useWheelPivot,
                        includeInducedDrag);

                    if (sample == null) continue;

                    snapshot.Surfaces.Add(sample);
                    AccumulateAxis(aggPitch, sample, ControlAxis.Pitch, snapshot.RightDir);
                    AccumulateAxis(aggYaw, sample, ControlAxis.Yaw, snapshot.VentralDir);
                    AccumulateAxis(aggRoll, sample, ControlAxis.Roll, snapshot.NoseDir);
                }
            }

            // 6. Assign Moment of Inertia, Angular Acceleration, Torque:Translation ratio & Instantaneous Pivot per axis
            float pitchInertia = useWheelPivot
                ? snapshot.TailStrike.PivotMomentOfInertia
                : snapshot.InertiaPitch;

            FinalizeAggregate(aggPitch, pitchInertia, snapshot.TotalMassTonnes, snapshot.CoM, snapshot.RightDir);
            FinalizeAggregate(aggYaw, snapshot.InertiaYaw, snapshot.TotalMassTonnes, snapshot.CoM, snapshot.VentralDir);
            FinalizeAggregate(aggRoll, snapshot.InertiaRoll, snapshot.TotalMassTonnes, snapshot.CoM, snapshot.NoseDir);

            // 7. Compute takeoff rotation torque & estimated rotation speed V_R about the rear wheel pivot
            if (snapshot.TailStrike.HasRearPivot)
            {
                ComputeTakeoffRotationMetrics(snapshot);
            }

            snapshot.Valid = true;
            return snapshot;
        }

        private static Part ResolvePhysicalHost(Part p)
        {
            if (p.physicalSignificance == Part.PhysicalSignificance.FULL)
                return p;

            Part cursor = p.parent != null ? p.parent : p.potentialParent;
            int guard = 0;
            while (cursor != null && cursor.physicalSignificance != Part.PhysicalSignificance.FULL && guard++ < 64)
            {
                Part next = cursor.parent != null ? cursor.parent : cursor.potentialParent;
                if (next == null) break;
                cursor = next;
            }
            return cursor != null ? cursor : p;
        }

        private static Vector3 GetPartWorldCoM(Part p)
        {
            if (p == null) return Vector3.zero;
            return p.transform.position + p.transform.rotation * p.CoMOffset;
        }

        private static void ComputeMomentOfInertia(VesselMechanicsSnapshot snapshot, List<MassElement> elements)
        {
            Quaternion invRef = Quaternion.Inverse(snapshot.RefRotation);
            double iPitch = 0.0;
            double iRoll = 0.0;
            double iYaw = 0.0;

            for (int i = 0; i < elements.Count; i++)
            {
                MassElement el = elements[i];
                Vector3 r = invRef * (el.WorldPos - snapshot.CoM);
                double m = el.Mass;

                // Parallel-axis contribution: I = m * d_perp^2
                // Local X = Pitch axis (Right), Local Y = Roll axis (Nose/Up), Local Z = Yaw axis (Ventral/Forward)
                iPitch += m * (r.y * (double)r.y + r.z * (double)r.z);
                iRoll += m * (r.x * (double)r.x + r.z * (double)r.z);
                iYaw += m * (r.x * (double)r.x + r.y * (double)r.y);

                // Approximate part self-inertia as a uniform cuboid of the part's extents
                if (el.UseSelfInertia && el.Part != null)
                {
                    Vector3 localSize = GetPartLocalExtents(el.Part);
                    // Transform part principal size roughly into vessel frame
                    Vector3 axisX = invRef * (el.Part.transform.right * localSize.x);
                    Vector3 axisY = invRef * (el.Part.transform.up * localSize.y);
                    Vector3 axisZ = invRef * (el.Part.transform.forward * localSize.z);

                    double sx = Math.Abs(axisX.x) + Math.Abs(axisY.x) + Math.Abs(axisZ.x);
                    double sy = Math.Abs(axisX.y) + Math.Abs(axisY.y) + Math.Abs(axisZ.y);
                    double sz = Math.Abs(axisX.z) + Math.Abs(axisY.z) + Math.Abs(axisZ.z);

                    double k = m / 12.0;
                    iPitch += k * (sy * sy + sz * sz);
                    iRoll += k * (sx * sx + sz * sz);
                    iYaw += k * (sx * sx + sy * sy);
                }
            }

            snapshot.InertiaPitch = Mathf.Max(0.01f, (float)iPitch);
            snapshot.InertiaRoll = Mathf.Max(0.01f, (float)iRoll);
            snapshot.InertiaYaw = Mathf.Max(0.01f, (float)iYaw);
        }

        private static Vector3 GetPartLocalExtents(Part part)
        {
            int id = part.GetInstanceID();
            Vector3 cached;
            if (CachedPartExtents.TryGetValue(id, out cached))
                return cached;

            Vector3 size = new Vector3(0.6f, 0.6f, 0.6f);
            try
            {
                Bounds[] bounds = PartGeometryUtil.GetPartColliderBounds(part);
                if (bounds != null && bounds.Length > 0)
                {
                    Bounds merged = PartGeometryUtil.MergeBounds(bounds, part.transform);
                    size = new Vector3(
                        Mathf.Clamp(merged.size.x, 0.15f, 30f),
                        Mathf.Clamp(merged.size.y, 0.15f, 30f),
                        Mathf.Clamp(merged.size.z, 0.15f, 30f));
                }
            }
            catch
            {
                // Keep safe fallback size
            }

            CachedPartExtents[id] = size;
            return size;
        }

        private static SurfaceForceSample EvaluateControlSurface(
            ModuleControlSurface cs,
            VesselMechanicsSnapshot snapshot,
            Vector3 refVel,
            double qPa,
            float mach,
            bool useWheelPivot,
            bool includeInducedDrag)
        {
            Part part = cs.part;
            if (part == null) return null;

            Transform baseTransform = GetBaseTransform(cs);
            if (baseTransform == null) return null;

            Transform partTr = part.partTransform != null ? part.partTransform : part.transform;
            Vector3 appPoint = partTr.TransformPoint(part.CoLOffset);

            // Lever origin: CoM in standard mode, or closest point on the rear-wheel ground contact axis in pivot mode
            Vector3 leverOrigin;
            if (useWheelPivot)
            {
                leverOrigin = ProjectPointOntoLine(
                    appPoint,
                    snapshot.TailStrike.PivotAxisCenter,
                    snapshot.TailStrike.PivotAxisDir);
            }
            else
            {
                leverOrigin = snapshot.CoM;
            }

            Vector3 leverArm = appPoint - leverOrigin;

            ModuleAeroSurface aeroBrake = cs as ModuleAeroSurface;
            bool pitchEnabled = !cs.ignorePitch;
            bool yawEnabled = !cs.ignoreYaw;
            // ModuleAeroSurface (AIRBRAKES) only uses pitch and yaw in stock KSP
            bool rollEnabled = aeroBrake == null && !cs.ignoreRoll;

            float authority = aeroBrake != null ? aeroBrake.aeroAuthorityLimiter : cs.authorityLimiter;

            // Compute neutral (zero-deflection) aerodynamic lift of the control surface portion
            Vector3 nVel;
            Vector3 neutralLiftVec;
            float neutralDot;
            float neutralAbsDot;
            SetupLiftingCoefficients(cs, baseTransform, refVel, out nVel, out neutralLiftVec, out neutralDot, out neutralAbsDot);
            Vector3 baseLift = EvaluateLiftVector(cs, nVel, neutralLiftVec, neutralDot, neutralAbsDot, qPa, mach, includeInducedDrag);

            // Evaluate each enabled axis independently so each arrow strictly represents that axis's force
            Vector3 pitchForce = pitchEnabled
                ? ComputeAxisControlForce(cs, aeroBrake, baseTransform, snapshot, nVel, neutralLiftVec, baseLift, qPa, mach, includeInducedDrag, snapshot.InputSign, 0f, 0f)
                : Vector3.zero;

            Vector3 yawForce = yawEnabled
                ? ComputeAxisControlForce(cs, aeroBrake, baseTransform, snapshot, nVel, neutralLiftVec, baseLift, qPa, mach, includeInducedDrag, 0f, snapshot.InputSign, 0f)
                : Vector3.zero;

            Vector3 rollForce = rollEnabled
                ? ComputeAxisControlForce(cs, aeroBrake, baseTransform, snapshot, nVel, neutralLiftVec, baseLift, qPa, mach, includeInducedDrag, 0f, 0f, snapshot.InputSign)
                : Vector3.zero;

            // Compute signed torque contributions about the active pivot along each vessel control axis
            // Verified against Unity left-handed Vector3.Cross: -Dot(Cross(r, F), axisDir) > 0 for Pitch-Up / Yaw-Right / Roll-Right
            float pitchTorque = -Vector3.Dot(Vector3.Cross(leverArm, pitchForce), snapshot.RightDir);
            float yawTorque = -Vector3.Dot(Vector3.Cross(leverArm, yawForce), snapshot.VentralDir);
            float rollTorque = -Vector3.Dot(Vector3.Cross(leverArm, rollForce), snapshot.NoseDir);

            return new SurfaceForceSample
            {
                Part = part,
                PartTitle = part.partInfo != null ? part.partInfo.title : part.name,
                ApplicationPoint = appPoint,
                HingeAxisWorld = (baseTransform.rotation * Vector3.right).normalized,
                PitchEnabled = pitchEnabled,
                YawEnabled = yawEnabled,
                RollEnabled = rollEnabled,
                AuthorityPercent = authority,
                PitchForce = pitchForce,
                YawForce = yawForce,
                RollForce = rollForce,
                LeverOrigin = leverOrigin,
                LeverArmLength = leverArm.magnitude,
                PitchTorque = pitchTorque,
                YawTorque = yawTorque,
                RollTorque = rollTorque
            };
        }

        /// <summary>
        /// Replicates KSP 1.12.5 ModuleControlSurface.FixedCtrlSurfaceUpdate and ModuleAeroSurface.CtrlSurfaceUpdate
        /// deflection logic, then computes the control-force delta (deflected - neutral) * ctrlSurfaceArea.
        /// Note: KSP always decides control surface deflection direction relative to the vessel CoM.
        /// </summary>
        private static Vector3 ComputeAxisControlForce(
            ModuleControlSurface cs,
            ModuleAeroSurface aeroBrake,
            Transform baseTransform,
            VesselMechanicsSnapshot snapshot,
            Vector3 nVel,
            Vector3 neutralLiftVec,
            Vector3 baseLift,
            double qPa,
            float mach,
            bool includeInducedDrag,
            float pitchInput,
            float yawInput,
            float rollInput)
        {
            float deflectionDeg;
            if (aeroBrake != null)
            {
                deflectionDeg = ComputeAeroSurfaceDeflectionDeg(
                    aeroBrake, baseTransform, snapshot, pitchInput, yawInput);
            }
            else
            {
                deflectionDeg = ComputeFixedCtrlSurfaceDeflectionDeg(
                    cs, baseTransform, snapshot, pitchInput, yawInput, rollInput);
            }

            if (Mathf.Abs(deflectionDeg) < 1e-4f)
                return Vector3.zero;

            // Rotate lift normal around the hinge axis by deflectionDeg (exact match to ModuleControlSurface.FixedUpdate)
            Vector3 hingeAxisWorld = baseTransform.rotation * Vector3.right;
            Quaternion airflowIncidence = Quaternion.AngleAxis(deflectionDeg, hingeAxisWorld);
            Vector3 deflectedLiftVec = airflowIncidence * neutralLiftVec;

            float deflDot = Vector3.Dot(nVel, deflectedLiftVec);
            float deflAbsDot = cs.omnidirectional ? Mathf.Abs(deflDot) : Mathf.Clamp01(deflDot);

            Vector3 deflectedLift = EvaluateLiftVector(cs, nVel, deflectedLiftVec, deflDot, deflAbsDot, qPa, mach, includeInducedDrag);

            // Control force delta generated solely by deflecting the movable portion of the surface
            return (deflectedLift - baseLift) * cs.ctrlSurfaceArea;
        }

        private static float ComputeFixedCtrlSurfaceDeflectionDeg(
            ModuleControlSurface cs,
            Transform baseTransform,
            VesselMechanicsSnapshot snapshot,
            float pitchInput,
            float yawInput,
            float rollInput)
        {
            Vector3 localCoM = baseTransform.InverseTransformPoint(snapshot.CoM);
            Vector3 localCoM_XZ = new Vector3(localCoM.x, 0f, localCoM.z);

            Vector3 inputVector = snapshot.RefRotation * new Vector3(
                cs.ignorePitch ? 0f : pitchInput,
                0f,
                cs.ignoreYaw ? 0f : yawInput);

            float action = Vector3.Dot(inputVector, baseTransform.rotation * Vector3.right);

            float roll = 0f;
            if (!cs.ignoreRoll && Mathf.Abs(rollInput) > 1e-5f && localCoM_XZ.sqrMagnitude > 1e-8f)
            {
                Vector3 refUpInBase = Quaternion.Inverse(baseTransform.rotation) * snapshot.NoseDir;
                float rollAlignFactor = 1f - (Mathf.Abs(Vector3.Dot(localCoM_XZ.normalized, refUpInBase)) * 0.5f + 0.5f);
                float alignSign = Mathf.Sign(Vector3.Dot(baseTransform.up, snapshot.NoseDir));
                float rangeSign = Mathf.Sign(cs.ctrlSurfaceRange);

                roll = Vector3.Dot(Vector3.right, localCoM_XZ)
                    * rollAlignFactor
                    * alignSign
                    * rollInput
                    * rangeSign;
            }

            // Canards ahead of CoM (localCoM.y < 0) invert pitch/yaw deflection
            if (localCoM.y < 0f)
            {
                action = -action;
            }

            float deflDir = GetDeflectionDirection(cs);
            action = deflDir * Mathf.Clamp(action - roll, -1f, 1f);
            action = cs.ctrlSurfaceRange * action * cs.authorityLimiter * 0.01f;

            float maxRange = 1.5f * Mathf.Abs(cs.ctrlSurfaceRange);
            action = Mathf.Clamp(action, -maxRange, maxRange);
            action *= deflDir;

            return action;
        }

        private static float ComputeAeroSurfaceDeflectionDeg(
            ModuleAeroSurface aero,
            Transform baseTransform,
            VesselMechanicsSnapshot snapshot,
            float pitchInput,
            float yawInput)
        {
            Vector3 refUp = snapshot.NoseDir;
            Vector3 toCoM = snapshot.CoM - baseTransform.position;

            Vector3 inputVector = snapshot.RefRotation * new Vector3(
                aero.ignorePitch ? 0f : pitchInput,
                0f,
                aero.ignoreYaw ? 0f : yawInput);

            Vector3 v4 = Vector3.Cross(
                Vector3.Project(baseTransform.up, -refUp),
                Vector3.ProjectOnPlane(toCoM, refUp));

            float action = Mathf.Clamp01(Vector3.Dot(inputVector, v4))
                * aero.ctrlSurfaceRange
                * aero.aeroAuthorityLimiter
                * 0.01f;

            float maxRange = 1.5f * Mathf.Abs(aero.ctrlSurfaceRange);
            return Mathf.Clamp(action, -maxRange, maxRange);
        }

        private static void SetupLiftingCoefficients(
            ModuleLiftingSurface ls,
            Transform baseTransform,
            Vector3 pointVelocity,
            out Vector3 nVel,
            out Vector3 liftVector,
            out float liftDot,
            out float absDot)
        {
            nVel = pointVelocity.normalized;

            switch (ls.transformDir)
            {
                case ModuleLiftingSurface.TransformDir.Z:
                    liftVector = baseTransform.forward;
                    break;
                case ModuleLiftingSurface.TransformDir.Y:
                    liftVector = baseTransform.up;
                    break;
                default:
                    liftVector = baseTransform.right;
                    break;
            }

            liftVector *= ls.transformSign;
            liftDot = Vector3.Dot(nVel, liftVector);
            absDot = ls.omnidirectional ? Mathf.Abs(liftDot) : Mathf.Clamp01(liftDot);
        }

        private static Vector3 EvaluateLiftVector(
            ModuleLiftingSurface ls,
            Vector3 nVel,
            Vector3 liftVector,
            float liftDot,
            float absDot,
            double qPa,
            float mach,
            bool includeInducedDrag)
        {
            if (ls.nodeEnabled && LiftAttachNodeField != null)
            {
                AttachNode node = LiftAttachNodeField.GetValue(ls) as AttachNode;
                if (node != null && node.attachedPart != null)
                    return Vector3.zero;
            }

            FloatCurve liftCurve = ls.liftCurve;
            FloatCurve liftMachCurve = ls.liftMachCurve;

            if (liftCurve == null || liftCurve.Curve == null || liftCurve.Curve.length == 0)
            {
                string curveName = string.IsNullOrEmpty(ls.liftingSurfaceCurve) ? "Default" : ls.liftingSurfaceCurve;
                var preset = PhysicsGlobals.GetLiftingSurfaceCurve(curveName) ?? PhysicsGlobals.GetLiftingSurfaceCurve("Default");
                if (preset != null)
                {
                    liftCurve = preset.liftCurve;
                    liftMachCurve = preset.liftMachCurve;
                }
            }

            if (liftCurve == null)
                return Vector3.zero;

            float machMult = liftMachCurve != null ? liftMachCurve.Evaluate(mach) : 1f;
            float liftScalar = Mathf.Sign(liftDot)
                * liftCurve.Evaluate(absDot)
                * machMult
                * ls.deflectionLiftCoeff;

            if (liftScalar == 0f || float.IsNaN(liftScalar) || float.IsInfinity(liftScalar))
                return Vector3.zero;

            liftScalar = (float)(qPa * PhysicsGlobals.LiftMultiplier * liftScalar);
            Vector3 force = -liftVector * liftScalar;

            // In stock KSP, perpendicularOnly defaults to false so deflected control surfaces also produce
            // an aft-tilted induced-drag component along -nVel. When includeInducedDrag is false, project
            // perpendicular to airflow to isolate pure lift/sideforce for teaching couples vs translation.
            if (ls.perpendicularOnly || !includeInducedDrag)
            {
                force = Vector3.ProjectOnPlane(force, -nVel);
            }

            return force;
        }

        private static Transform GetBaseTransform(ModuleControlSurface cs)
        {
            if (BaseTransformField != null)
            {
                Transform t = BaseTransformField.GetValue(cs) as Transform;
                if (t != null) return t;
            }

            ModuleLiftingSurface ls = cs;
            if (!string.IsNullOrEmpty(ls.transformName) && cs.part != null)
            {
                Transform found = cs.part.FindModelTransform(ls.transformName);
                if (found != null) return found;
            }

            return cs.transform;
        }

        private static float GetDeflectionDirection(ModuleControlSurface cs)
        {
            if (DeflectionDirectionField != null)
            {
                object val = DeflectionDirectionField.GetValue(cs);
                if (val is float f && Mathf.Abs(f) > 1e-4f)
                    return f;
            }
            return 1f;
        }

        private static void AccumulateAxis(AxisAggregate agg, SurfaceForceSample sample, ControlAxis axis, Vector3 axisDir)
        {
            if (!sample.IsEnabled(axis)) return;

            Vector3 force = sample.GetForce(axis);
            float mag = force.magnitude;
            if (mag < 1e-4f) return;

            agg.ContributingSurfaces++;
            agg.NetTranslationForce += force;
            agg.SumOfForceMagnitudes += mag;

            Vector3 lever = sample.ApplicationPoint - sample.LeverOrigin;
            agg.NetTorqueWorld += Vector3.Cross(lever, force);
            agg.AxisTorque += -Vector3.Dot(Vector3.Cross(lever, force), axisDir);
        }

        private static void FinalizeAggregate(
            AxisAggregate agg,
            float inertia,
            float totalMassTonnes,
            Vector3 coM,
            Vector3 axisDirNormalized)
        {
            agg.MomentOfInertia = Mathf.Max(0.01f, inertia);
            agg.SignedAngularAccelRad = agg.AxisTorque / agg.MomentOfInertia;
            agg.AngularAccelRad = Mathf.Abs(agg.SignedAngularAccelRad);
            agg.RotationAxisWorld = axisDirNormalized;

            float safeMass = Mathf.Max(1e-4f, totalMassTonnes);
            agg.RadiusOfGyration = Mathf.Sqrt(agg.MomentOfInertia / safeMass);

            // Force perpendicular to the rotation axis drives planar motion & shifts the instantaneous pivot
            Vector3 netFPerp = Vector3.ProjectOnPlane(agg.NetTranslationForce, axisDirNormalized);
            float netFMag = agg.NetForceMagnitude;
            agg.LinearAccelCoM = netFMag / safeMass;
            agg.RotationalAccelAtKg = agg.AngularAccelRad * agg.RadiusOfGyration;

            float absTorque = Mathf.Abs(agg.AxisTorque);
            if (agg.ContributingSurfaces == 0)
            {
                agg.TorqueToForceRatio = 0f;
                agg.RotationShare = 0f;
                agg.HasInstantaneousPivot = false;
                agg.InstantaneousPivotWorld = coM;
                agg.InstantaneousPivotOffset = Vector3.zero;
                agg.InstantaneousPivotDistance = 0f;
                return;
            }

            if (!agg.HasSignificantNetTranslation && absTorque > 1e-4f)
            {
                agg.TorqueToForceRatio = float.PositiveInfinity;
                agg.RotationShare = 1f;
            }
            else if (netFMag > 1e-4f)
            {
                agg.TorqueToForceRatio = absTorque / netFMag;
                float denom = agg.RotationalAccelAtKg + agg.LinearAccelCoM;
                agg.RotationShare = denom > 1e-6f ? Mathf.Clamp01(agg.RotationalAccelAtKg / denom) : 0f;
            }
            else
            {
                agg.TorqueToForceRatio = 0f;
                agg.RotationShare = 0f;
            }

            // Instantaneous Center of Zero Acceleration in free flight:
            // In Unity's left-handed frame, a_rot(rho) = alpha * Cross(rho, e), so solving
            // a_CoM_perp + alpha * Cross(rho, e) = 0 yields rho = Cross(a_CoM_perp, e) / alpha.
            if (agg.AngularAccelRad > 1e-4f)
            {
                Vector3 aCoMPerp = netFPerp / safeMass;
                Vector3 rho = agg.HasSignificantNetTranslation
                    ? Vector3.Cross(aCoMPerp, axisDirNormalized) / agg.SignedAngularAccelRad
                    : Vector3.zero;

                agg.HasInstantaneousPivot = true;
                agg.InstantaneousPivotOffset = rho;
                agg.InstantaneousPivotDistance = rho.magnitude;
                agg.InstantaneousPivotWorld = coM + rho;
            }
            else
            {
                agg.HasInstantaneousPivot = false;
                agg.InstantaneousPivotOffset = Vector3.zero;
                agg.InstantaneousPivotDistance = float.PositiveInfinity;
                agg.InstantaneousPivotWorld = coM;
            }
        }

        private static void ComputeTakeoffRotationMetrics(VesselMechanicsSnapshot snapshot)
        {
            TailStrikeAnalysis ts = snapshot.TailStrike;
            const float g0 = 9.80665f;

            // Project CoM onto the rear wheel ground contact axis
            ts.CoMProjectionOnAxis = ProjectPointOntoLine(snapshot.CoM, ts.PivotAxisCenter, ts.PivotAxisDir);
            Vector3 pivotToCoM = snapshot.CoM - ts.CoMProjectionOnAxis;

            // Positive means CoM sits AHEAD of the rear landing gear (standard tricycle gear -> nose-down gravity torque)
            ts.CoMFwdOfPivot = -Vector3.Dot(pivotToCoM, ts.RunwayAftDir);
            ts.GravityForceKN = snapshot.TotalMassTonnes * g0;
            ts.GravityNoseDownTorque = ts.GravityForceKN * ts.CoMFwdOfPivot;

            // Parallel-axis theorem: I_pivot = I_CoM + M * d^2 (d = full perpendicular distance from CoM to pivot axis)
            float dSq = pivotToCoM.sqrMagnitude;
            ts.PivotMomentOfInertia = snapshot.InertiaPitch + snapshot.TotalMassTonnes * dSq;

            // Compute pure pitch-UP (+1) control surface torque about the rear wheel pivot axis
            // regardless of current inputSign toggle so rotation authority readout is always pitch-up.
            float pitchUpSign = snapshot.InputSign;
            float pitchUpTorqueAboutPivot = 0f;

            for (int i = 0; i < snapshot.Surfaces.Count; i++)
            {
                SurfaceForceSample s = snapshot.Surfaces[i];
                if (!s.PitchEnabled) continue;

                // Undo inputSign if user flipped to -Pitch so we always evaluate Pitch-UP for takeoff rotation
                Vector3 pitchUpForce = s.PitchForce * pitchUpSign;
                Vector3 axisPoint = ProjectPointOntoLine(s.ApplicationPoint, ts.PivotAxisCenter, ts.PivotAxisDir);
                Vector3 r = s.ApplicationPoint - axisPoint;
                pitchUpTorqueAboutPivot += -Vector3.Dot(Vector3.Cross(r, pitchUpForce), snapshot.RightDir);
            }

            ts.PitchControlTorqueAboutPivot = pitchUpTorqueAboutPivot;

            // Since aero torque scales with v^2, V_R = v_ref * sqrt(tau_gravity / tau_pitch_up)
            if (ts.GravityNoseDownTorque <= 0f)
            {
                ts.EstimatedRotationSpeed = 0f; // Already tail-heavy!
            }
            else if (pitchUpTorqueAboutPivot > 1e-4f)
            {
                ts.EstimatedRotationSpeed = snapshot.ReferenceSpeed *
                    Mathf.Sqrt(ts.GravityNoseDownTorque / pitchUpTorqueAboutPivot);
            }
            else
            {
                ts.EstimatedRotationSpeed = float.NaN; // Cannot overcome gravity nose-down torque
            }
        }

        public static Vector3 ProjectPointOntoLine(Vector3 point, Vector3 linePoint, Vector3 lineDirNormalized)
        {
            float t = Vector3.Dot(point - linePoint, lineDirNormalized);
            return linePoint + lineDirNormalized * t;
        }

        private struct MassElement
        {
            public Part Part;
            public float Mass;
            public Vector3 WorldPos;
            public bool UseSelfInertia;
        }
    }
}
