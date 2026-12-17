# Control Forces Lab

A classroom physics visualization mod for **Kerbal Space Program 1.12.x** (VAB & SPH) designed for teaching **torque ($\tau = r \times F$)**, **levers & fulcrums**, **force couples vs. net translational force**, **moment of inertia ($I$)**, and **takeoff rotation / tail-strike geometry**.

### Download (For Students & Players)

- **Direct Download (v1.1.1):** [ControlForcesLab-v1.1.1.zip](https://github.com/tryingtothinkagain/Control-Forces-Lab/releases/download/v1.1.1/ControlForcesLab-v1.1.1.zip)
- **All Releases:** https://github.com/tryingtothinkagain/Control-Forces-Lab/releases/latest

**3-Step Install:**
1. Download `ControlForcesLab-v1.1.1.zip` above and unzip it.
2. Open the unzipped `GameData` folder and copy the `ControlForcesLab` folder into your `Kerbal Space Program/GameData/` folder (so the path ends with `GameData/ControlForcesLab/Plugins/ControlForcesLab.dll`).
3. Launch KSP, enter the **SPH** or **VAB**, and click the **Control Forces Lab** lever/fulcrum icon on the right-hand toolbar (or press **`Alt+T`**).

---

## Features

### 1. CoM Flight Torque Mode (Default)
- **Axis-Filtered 3D Control Force Arrows**: Visualizes where each aerodynamic control surface (`ModuleControlSurface` and `ModuleAeroSurface` / AIRBRAKES) applies force using KSP 1.12.5's exact deflection and lift-curve math.
  - **Strictly respects per-surface axis permissions**: arrows are only shown for the axes each surface is allowed to control (`!ignorePitch`, `!ignoreYaw`, `!ignoreRoll`), and respond live to authority limiter changes and part dragging.
  - Color-coded by control axis: **Pitch** (orange-red), **Yaw** (sky cyan), **Roll** (emerald green).
  - Filter by `All`, `Pitch`, `Yaw`, or `Roll`, and flip commanded input (`+ Input` vs. `- Input`) with one click.
- **Subtle Lever-Arm Lines**: Thin dashed lines connect the Center of Mass (CoM) to each active control surface's force application point (`CoLOffset`), softly visible through the hull via toggleable two-pass X-ray rendering.
- **Net Translational Force Vectors**: When one or more control surfaces combine into an unbalanced linear force rather than cancelling into a pure force couple (for example, twin rear elevators both pushing down, or larger forward canards overpowering smaller rear elevons), a bold double-headed **`Net Trans. Force`** arrow appears at the CoM showing $\vec{F}_{\text{net}} = \sum \vec{F}_i$.
  - Defaults to pure perpendicular aerodynamic lift/sideforce so symmetric couples cleanly show `0 (couple)`.
  - Includes an optional **`Include Aft Drag`** toggle to add KSP's aft-tilted flap-deflection induced-drag component (`perpendicularOnly = false`) when introducing drag from control deflections.
- **Torque : Translation Balance Bar & Effective Ratio (`τ/F`)**: Visual dual-color split bar in the HUD comparing rotational acceleration at the craft's radius of gyration ($a_{\text{rot}} = \alpha \sqrt{I/M}$) against linear CoM acceleration ($a_{\text{trans}} = F_{\text{net}} / M$), alongside the exact effective lever ratio $\tau / F_{\text{net}}$ (in `kN·m` per `kN` = meters; `∞` for a pure couple).
- **3D Instantaneous Pivot Marker**: Displays the exact center of zero linear acceleration ($\vec{\rho} = \dfrac{\vec{a}_{\text{CoM},\perp} \times \hat{e}}{\alpha}$) where the craft instantaneously rotates for each active axis—centered directly on the CoM for a pure couple, and visibly shifted along a dashed connector line (with hinge pin and target rings) whenever an unbalanced net force accompanies torque.
- **Moment of Inertia & Angular Acceleration**: Live Pitch, Yaw, and Roll readout of torque ($\tau$, kN·m), Moment of Inertia ($I$, t·m²), and estimated angular acceleration ($\alpha = |\tau| / I$, °/s²) at a configurable Kerbin sea-level reference airspeed.

### 2. Rear Wheel Pivot + Tail-Strike Mode (Alt Display Mode)
Switch to **Rear Wheel Pivot + Tail Strike** in the toolbar window to demonstrate runway takeoff mechanics:
- **Rear Landing Wheel Pivot Axis**: Detects deployed landing gear wheel ground-contact points, identifies the rear main landing gear, and renders a teal **fulcrum axis bar** with classic fulcrum triangles beneath the rear wheels.
- **Takeoff Seesaw Balance**:
  - Re-anchors control-surface lever arms to the **rear landing wheel pivot axis** instead of the CoM.
  - Shows the downward **Weight ($m\vec{g}$)** arrow at the CoM with its horizontal moment arm $d$ ahead of the rear wheels.
  - Reports gravity nose-down torque, pitch-up control torque about the rear wheels, **Parallel-Axis Moment of Inertia** ($I_{\text{pivot}} = I_{\text{CoM}} + M d^2$), and estimated rotation speed $V_R$ (control surface torque vs. weight torque, neglecting static wing lift and thrust offset).
- **Exact Tail-Strike Angle Line**:
  - Scans craft geometry behind the rear landing gear to locate the exact point that will contact the runway first during rotation.
  - Draws the resting **runway reference line**, the **tail-strike line** from the rear wheel ground-contact axis to the critical tail point, and a color-coded **angle arc & sector** (Green $\ge 15^\circ$, Amber $8^\circ\text{–}15^\circ$, Red $< 8^\circ$) naming the first-contact part.

---

## Installation

1. Copy the `GameData/ControlForcesLab` folder into your KSP `GameData` directory:
   ```
   <Your KSP Install>/GameData/ControlForcesLab/
   ```
2. Launch Kerbal Space Program and enter the **SPH** or **VAB**.
3. Click the **Control Forces Lab** fulcrum/lever icon on the right-hand AppLauncher toolbar (or press **`Alt+T`**) to toggle the HUD panel.

---

## Building from Source

Requires the .NET SDK with .NET Framework 4.7.2 targeting pack and a local KSP 1.12.x installation:

```powershell
dotnet build ControlForcesLab.csproj -c Release -p:KspDir="C:\Path\To\Kerbal Space Program"
```

The build automatically copies the compiled plugin to `GameData/ControlForcesLab/Plugins/ControlForcesLab.dll`.

---

## Suggested Classroom Demonstrations

1. **Force Couples vs. Net Translational Force**: Mount twin elevators at the tail and filter to `Pitch` — both arrows push downward and a large **Net Trans. Force** arrow appears at the CoM. Add matching forward canards and watch the net translational force vanish while pitch torque doubles.
2. **Axis Permissions (`Pitch / Yaw / Roll`)**: Place a vertical tail fin above the CoM and filter to `Roll` — with `Roll` left enabled, it pushes sideways and induces a net translational sideslip force. Right-click the fin to disable `Roll` and `Pitch`, leaving only its cyan `Yaw` vector.
3. **Moment of Inertia ($I = \sum m r^2$)**: Mount two full fuel tanks near the fuselage, note $I_{\text{roll}}$ and $\alpha_{\text{roll}}$, then slide the tanks out to the wingtips — same mass, same CoM, same ailerons, dramatically higher $I_{\text{roll}}$ and lower $\alpha_{\text{roll}}$.
4. **Takeoff Rotation vs. Tail-Strike Tradeoff**: Switch to **Rear Wheel Pivot + Tail Strike** and slide the rear landing gear forward and backward behind the CoM to explore the real-world aerospace tradeoff between easy takeoff rotation and tail-strike clearance.

---

## License

Released under the [MIT License](LICENSE).

