using System.Collections.Generic;
using UnityEngine;

namespace ControlTorqueLab
{
    public enum ControlAxis
    {
        Pitch = 0,
        Yaw = 1,
        Roll = 2
    }

    public enum AxisFilter
    {
        All = 0,
        Pitch = 1,
        Yaw = 2,
        Roll = 3
    }

    public enum DisplayMode
    {
        CoMTorque = 0,
        RearWheelPivot = 1
    }

    public static class LabColors
    {
        // High-contrast, projector-friendly palette
        public static readonly Color Pitch = new Color(1.00f, 0.42f, 0.16f, 0.96f);        // Vivid Orange-Red
        public static readonly Color Yaw = new Color(0.16f, 0.78f, 1.00f, 0.96f);          // Bright Sky Cyan
        public static readonly Color Roll = new Color(0.32f, 0.92f, 0.42f, 0.96f);         // Vivid Emerald Green

        public static readonly Color LeverLine = new Color(0.92f, 0.94f, 0.98f, 0.45f);    // Subtle cool white
        public static readonly Color CoMMarker = new Color(1.00f, 0.88f, 0.18f, 0.95f);    // Gold CoM indicator

        public static readonly Color NetHighlight = new Color(1.00f, 0.95f, 0.45f, 1.00f); // Bright gold core/ring
        public static readonly Color WeightForce = new Color(0.95f, 0.30f, 0.72f, 0.96f);  // Magenta gravity arrow

        public static readonly Color WheelAxis = new Color(0.25f, 0.95f, 0.88f, 0.96f);    // Teal pivot axis
        public static readonly Color WheelRing = new Color(0.35f, 0.90f, 1.00f, 0.85f);    // Wheel contact ring
        public static readonly Color RunwayLine = new Color(0.85f, 0.88f, 0.92f, 0.65f);   // Runway reference

        public static readonly Color TailStrikeSafe = new Color(0.30f, 0.92f, 0.45f, 0.96f);
        public static readonly Color TailStrikeWarn = new Color(1.00f, 0.76f, 0.18f, 0.96f);
        public static readonly Color TailStrikeDanger = new Color(1.00f, 0.24f, 0.24f, 0.98f);

        public static Color ForAxis(ControlAxis axis)
        {
            switch (axis)
            {
                case ControlAxis.Pitch: return Pitch;
                case ControlAxis.Yaw: return Yaw;
                case ControlAxis.Roll: return Roll;
                default: return Color.white;
            }
        }

        public static string AxisName(ControlAxis axis)
        {
            switch (axis)
            {
                case ControlAxis.Pitch: return "Pitch";
                case ControlAxis.Yaw: return "Yaw";
                case ControlAxis.Roll: return "Roll";
                default: return string.Empty;
            }
        }

        public static Color ForTailStrikeAngle(float angleDeg)
        {
            if (angleDeg < 8f) return TailStrikeDanger;
            if (angleDeg < 15f) return TailStrikeWarn;
            return TailStrikeSafe;
        }
    }

    public sealed class SurfaceForceSample
    {
        public Part Part;
        public string PartTitle;
        public Vector3 ApplicationPoint;    // World-space CoL position where KSP applies lift force
        public Vector3 HingeAxisWorld;      // World-space control surface hinge axis (for slight arrow de-overlapping)
        public bool PitchEnabled;
        public bool YawEnabled;
        public bool RollEnabled;
        public float AuthorityPercent;

        // Control force delta vectors (kN) for unit input (+1 or -1 depending on inputSign) on each axis
        public Vector3 PitchForce;
        public Vector3 YawForce;
        public Vector3 RollForce;

        // Active lever origin used for current mode (CoM in standard mode, closest point on rear-wheel axis in pivot mode)
        public Vector3 LeverOrigin;
        public float LeverArmLength;        // |ApplicationPoint - LeverOrigin| in meters

        // Torque contribution about current pivot along each vessel control axis (kN*m)
        public float PitchTorque;
        public float YawTorque;
        public float RollTorque;

        public Vector3 GetForce(ControlAxis axis)
        {
            switch (axis)
            {
                case ControlAxis.Pitch: return PitchForce;
                case ControlAxis.Yaw: return YawForce;
                case ControlAxis.Roll: return RollForce;
                default: return Vector3.zero;
            }
        }

        public bool IsEnabled(ControlAxis axis)
        {
            switch (axis)
            {
                case ControlAxis.Pitch: return PitchEnabled;
                case ControlAxis.Yaw: return YawEnabled;
                case ControlAxis.Roll: return RollEnabled;
                default: return false;
            }
        }

        public float GetTorque(ControlAxis axis)
        {
            switch (axis)
            {
                case ControlAxis.Pitch: return PitchTorque;
                case ControlAxis.Yaw: return YawTorque;
                case ControlAxis.Roll: return RollTorque;
                default: return 0f;
            }
        }
    }

    public sealed class AxisAggregate
    {
        public ControlAxis Axis;
        public int ContributingSurfaces;
        public Vector3 NetTranslationForce;   // Vector sum of surface forces (kN)
        public float SumOfForceMagnitudes;    // Scalar sum of individual force magnitudes (kN)
        public Vector3 NetTorqueWorld;        // Sum(r x F) in world space (kN*m)
        public float AxisTorque;              // Signed component of NetTorqueWorld along this control axis (kN*m)
        public float MomentOfInertia;         // Moment of inertia about this axis (t*m^2)
        public float AngularAccelRad;         // |AxisTorque| / MomentOfInertia (rad/s^2)
        public float SignedAngularAccelRad;   // AxisTorque / MomentOfInertia (rad/s^2)

        // Torque : Translation ratio metrics
        public float RadiusOfGyration;        // k_g = sqrt(I / M) in meters
        public float LinearAccelCoM;          // a_trans = F_net / M in m/s^2
        public float RotationalAccelAtKg;     // a_rot = |alpha| * k_g in m/s^2
        public float TorqueToForceRatio;      // |AxisTorque| / F_net in kN*m per kN (= meters); PositiveInfinity for pure couple
        public float RotationShare;           // a_rot / (a_rot + a_trans) in [0, 1]

        // Instantaneous center of zero acceleration (actual instantaneous pivot point in free flight)
        public bool HasInstantaneousPivot;
        public Vector3 InstantaneousPivotWorld;
        public Vector3 InstantaneousPivotOffset;
        public float InstantaneousPivotDistance;
        public Vector3 RotationAxisWorld;

        public float NetForceMagnitude => NetTranslationForce.magnitude;

        // 0 = pure couple (forces cancel), 1 = pure translation (all forces aligned)
        public float TranslationFraction =>
            SumOfForceMagnitudes > 1e-4f ? Mathf.Clamp01(NetForceMagnitude / SumOfForceMagnitudes) : 0f;

        public bool HasSignificantNetTranslation =>
            ContributingSurfaces > 0 && NetForceMagnitude > 0.05f && TranslationFraction > 0.05f;
    }

    public sealed class WheelContactInfo
    {
        public Part Part;
        public string PartTitle;
        public Vector3 HubPosition;
        public Vector3 ContactPoint;
        public float Radius;
        public float AftCoord;          // Distance behind CoM along craft aft direction (m)
        public bool IsRearPivotWheel;
        public bool IsRetracted;
    }

    public sealed class TailStrikeAnalysis
    {
        public bool HasWheels;
        public bool HasRearPivot;
        public bool AnyWheelRetracted;
        public bool RearWheelsAheadOfCoM;      // True if craft is a taildragger/unusual layout with no gear aft of CoM

        public readonly List<WheelContactInfo> AllWheels = new List<WheelContactInfo>();
        public readonly List<WheelContactInfo> RearWheels = new List<WheelContactInfo>();

        public Vector3 PivotAxisCenter;        // Center of rear landing gear ground contact axis
        public Vector3 PivotAxisDir;           // Unit lateral direction of the pivot axis (right wing direction)
        public Vector3 PivotAxisStart;         // Visual bar start (past left-most rear wheel)
        public Vector3 PivotAxisEnd;           // Visual bar end (past right-most rear wheel)

        public Vector3 RunwayAftDir;           // Unit vector pointing aft along resting runway surface
        public Vector3 RunwayUpDir;            // Unit vector perpendicular upward from resting runway surface

        // Gravity / rotation balance around the rear wheel pivot axis
        public Vector3 CoMProjectionOnAxis;    // Point on pivot axis closest to CoM
        public float CoMFwdOfPivot;            // Horizontal distance CoM sits ahead of rear wheels (m; >0 means nose-heavy)
        public float GravityForceKN;           // Weight = Mass * g0 (kN)
        public float GravityNoseDownTorque;    // Weight * CoMFwdOfPivot (kN*m)
        public float PitchControlTorqueAboutPivot; // Pitch-up control surface torque about rear wheel pivot (kN*m)
        public float PivotMomentOfInertia;     // I_pitch_CoM + M * d^2 (parallel-axis theorem, t*m^2)
        public float EstimatedRotationSpeed;   // m/s where pitch control torque matches gravity nose-down torque (NaN if unreachable)

        // Tail-strike clearance geometry
        public bool HasTailStrikePoint;
        public Vector3 TailStrikeOrigin;       // Point on the rear wheel ground contact axis aligned with TailStrikePoint
        public Vector3 TailStrikePoint;        // Exact point on tail that hits the runway first
        public string TailStrikePartTitle;
        public float TailStrikeAngleDeg;       // Minimum pitch-up angle (deg) before striking runway
        public float TailAftDistance;          // Distance aft from rear wheel contact axis along runway (m)
        public float TailHeightAboveRunway;    // Height above resting runway plane (m)
    }

    public sealed class VesselMechanicsSnapshot
    {
        public bool Valid;
        public string StatusMessage;

        public Vector3 CoM;
        public float TotalMassTonnes;
        public int PhysicalPartCount;

        // Vessel reference directions in world space
        public Vector3 NoseDir;     // refTransform.up (flight direction)
        public Vector3 RightDir;    // refTransform.right (pitch axis)
        public Vector3 VentralDir;  // refTransform.forward (yaw axis, belly/down in SPH)
        public Quaternion RefRotation;

        // Moment of inertia about CoM in t*m^2
        public float InertiaPitch;
        public float InertiaYaw;
        public float InertiaRoll;

        public float ReferenceSpeed;
        public double ReferenceDensity;
        public double ReferenceDynamicPressurePa;
        public float InputSign;

        public readonly List<SurfaceForceSample> Surfaces = new List<SurfaceForceSample>();
        public AxisAggregate PitchAggregate = new AxisAggregate { Axis = ControlAxis.Pitch };
        public AxisAggregate YawAggregate = new AxisAggregate { Axis = ControlAxis.Yaw };
        public AxisAggregate RollAggregate = new AxisAggregate { Axis = ControlAxis.Roll };

        public TailStrikeAnalysis TailStrike = new TailStrikeAnalysis();

        public AxisAggregate GetAggregate(ControlAxis axis)
        {
            switch (axis)
            {
                case ControlAxis.Pitch: return PitchAggregate;
                case ControlAxis.Yaw: return YawAggregate;
                case ControlAxis.Roll: return RollAggregate;
                default: return PitchAggregate;
            }
        }
    }
}
