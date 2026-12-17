using System;
using KSP.UI.Screens;
using UnityEngine;

namespace ControlForcesLab
{
    /// <summary>
    /// Main VAB/SPH addon for Control Forces Lab.
    /// Registers an AppLauncher toolbar button, tracks vessel edits and part tweakable changes in real time,
    /// renders the 3D force/lever/pivot/tail-strike overlays, and displays a compact classroom physics HUD.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    public sealed class ControlForcesLabAddon : MonoBehaviour
    {
        private const int WindowId = 847291;
        private const string ClickLockId = "ControlForcesLab_WindowHover";
        private const float RefreshIntervalSec = 0.08f;

        private readonly OverlaySettings _settings = new OverlaySettings();
        private readonly OverlayRenderer _renderer = new OverlayRenderer();

        private VesselMechanicsSnapshot _snapshot;
        private ApplicationLauncherButton _toolbarButton;
        private Texture2D _toolbarIcon;

        private bool _windowVisible;
        private bool _hasHoverLock;
        private bool _showSurfaceBreakdown;
        private bool _dirty = true;
        private bool _forceGeometryRefresh = true;
        private float _lastRefreshTime;
        private Vector2 _surfaceScrollPos;

        private Rect _windowRect = new Rect(310f, 70f, 465f, 540f);
        private bool _stylesInitialized;
        private GUIStyle _windowStyle;
        private GUIStyle _headerStyle;
        private GUIStyle _sectionStyle;
        private GUIStyle _mutedStyle;
        private GUIStyle _valueStyle;
        private GUIStyle _barLabelStyle;
        private GUIStyle _compactBtnStyle;
        private GUIStyle _activeBtnStyle;
        private GUIStyle _checkOnStyle;
        private GUIStyle _checkOffStyle;
        private Texture2D _activeBtnTex;
        private Texture2D _checkOnTex;
        private Texture2D _checkOffTex;
        private Texture2D _barBgTex;
        private Texture2D _barTransTex;
        private Texture2D _barPitchTex;
        private Texture2D _barYawTex;
        private Texture2D _barRollTex;

        private void Awake()
        {
            GameEvents.onGUIApplicationLauncherReady.Add(OnAppLauncherReady);
            GameEvents.onGUIApplicationLauncherUnreadifying.Add(OnAppLauncherUnreadifying);
            GameEvents.onEditorShipModified.Add(OnEditorShipModified);
            GameEvents.onEditorPartEvent.Add(OnEditorPartEvent);
            GameEvents.onEditorLoad.Add(OnEditorLoad);
            GameEvents.onEditorUndo.Add(OnEditorUndoRedo);
            GameEvents.onEditorRedo.Add(OnEditorUndoRedo);
            GameEvents.onEditorRestart.Add(OnEditorRestart);
            GameEvents.onEditorVariantApplied.Add(OnEditorVariantApplied);
        }

        private void Start()
        {
            // Default to RearWheelPivot-friendly airspeed or standard 100 m/s
            _settings.ReferenceSpeedMs = 100f;
            _settings.Enabled = true;
            _windowVisible = false;

            if (ApplicationLauncher.Ready)
            {
                AddToolbarButton();
            }

            MarkDirty(forceGeometry: true);
        }

        private void OnDestroy()
        {
            GameEvents.onGUIApplicationLauncherReady.Remove(OnAppLauncherReady);
            GameEvents.onGUIApplicationLauncherUnreadifying.Remove(OnAppLauncherUnreadifying);
            GameEvents.onEditorShipModified.Remove(OnEditorShipModified);
            GameEvents.onEditorPartEvent.Remove(OnEditorPartEvent);
            GameEvents.onEditorLoad.Remove(OnEditorLoad);
            GameEvents.onEditorUndo.Remove(OnEditorUndoRedo);
            GameEvents.onEditorRedo.Remove(OnEditorUndoRedo);
            GameEvents.onEditorRestart.Remove(OnEditorRestart);
            GameEvents.onEditorVariantApplied.Remove(OnEditorVariantApplied);

            RemoveHoverLock();
            RemoveToolbarButton();
            _renderer.Dispose();
            CraftMechanicsCalculator.ClearCaches();
            LandingGearAnalyzer.ClearCaches();

            if (_toolbarIcon != null)
            {
                Destroy(_toolbarIcon);
                _toolbarIcon = null;
            }
            DestroyTex(ref _activeBtnTex);
            DestroyTex(ref _checkOnTex);
            DestroyTex(ref _checkOffTex);
            DestroyTex(ref _barBgTex);
            DestroyTex(ref _barTransTex);
            DestroyTex(ref _barPitchTex);
            DestroyTex(ref _barYawTex);
            DestroyTex(ref _barRollTex);
        }

        private static void DestroyTex(ref Texture2D tex)
        {
            if (tex != null)
            {
                Destroy(tex);
                tex = null;
            }
        }

        private void OnDisable()
        {
            RemoveHoverLock();
        }

        private void UpdateHoverLock(bool hoveringWindow)
        {
            if (hoveringWindow && !_hasHoverLock)
            {
                InputLockManager.SetControlLock(
                    ControlTypes.EDITOR_PAD_PICK_PLACE | ControlTypes.EDITOR_PAD_PICK_COPY | ControlTypes.EDITOR_GIZMO_TOOLS,
                    ClickLockId);
                _hasHoverLock = true;
            }
            else if (!hoveringWindow && _hasHoverLock)
            {
                RemoveHoverLock();
            }
        }

        private void RemoveHoverLock()
        {
            if (_hasHoverLock)
            {
                InputLockManager.RemoveControlLock(ClickLockId);
                _hasHoverLock = false;
            }
        }

        private void OnAppLauncherReady()
        {
            AddToolbarButton();
        }

        private void OnAppLauncherUnreadifying(GameScenes scene)
        {
            RemoveToolbarButton();
        }

        private void AddToolbarButton()
        {
            if (_toolbarButton != null || ApplicationLauncher.Instance == null)
                return;

            if (_toolbarIcon == null)
                _toolbarIcon = BuildToolbarIcon();

            _toolbarButton = ApplicationLauncher.Instance.AddModApplication(
                OnToolbarToggleOn,
                OnToolbarToggleOff,
                null,
                null,
                null,
                null,
                ApplicationLauncher.AppScenes.VAB | ApplicationLauncher.AppScenes.SPH,
                _toolbarIcon);
        }

        private void RemoveToolbarButton()
        {
            if (_toolbarButton != null && ApplicationLauncher.Instance != null)
            {
                ApplicationLauncher.Instance.RemoveModApplication(_toolbarButton);
                _toolbarButton = null;
            }
        }

        private void OnToolbarToggleOn()
        {
            _windowVisible = true;
            _settings.Enabled = true;
            MarkDirty(forceGeometry: true);
        }

        private void OnToolbarToggleOff()
        {
            _windowVisible = false;
        }

        private void OnEditorShipModified(ShipConstruct ship) => MarkDirty(forceGeometry: true);
        private void OnEditorPartEvent(ConstructionEventType evt, Part part) => MarkDirty(forceGeometry: true);
        private void OnEditorLoad(ShipConstruct ship, CraftBrowserDialog.LoadType loadType) => MarkDirty(forceGeometry: true);
        private void OnEditorUndoRedo(ShipConstruct ship) => MarkDirty(forceGeometry: true);
        private void OnEditorRestart()
        {
            CraftMechanicsCalculator.ClearCaches();
            LandingGearAnalyzer.ClearCaches();
            MarkDirty(forceGeometry: true);
        }
        private void OnEditorVariantApplied(Part part, PartVariant variant) => MarkDirty(forceGeometry: true);

        private void MarkDirty(bool forceGeometry = false)
        {
            _dirty = true;
            if (forceGeometry)
            {
                _forceGeometryRefresh = true;
                LandingGearAnalyzer.InvalidateTailStrikeCache();
            }
        }

        private void Update()
        {
            if (!HighLogic.LoadedSceneIsEditor || EditorLogic.fetch == null)
                return;

            // Optional keyboard shortcut Alt+T to open/close panel without interfering with VAB/SPH part keys
            if ((Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)) &&
                Input.GetKeyDown(KeyCode.T) &&
                !EditorLogic.fetch.AnyTextFieldHasFocus())
            {
                _windowVisible = !_windowVisible;
                if (_toolbarButton != null)
                {
                    if (_windowVisible) _toolbarButton.SetTrue(false);
                    else _toolbarButton.SetFalse(false);
                }
                MarkDirty(forceGeometry: false);
            }

            if (!_settings.Enabled && !_windowVisible)
                return;

            // Periodically re-evaluate at ~12 Hz so Part Action Window changes (Pitch/Yaw/Roll toggles,
            // Authority Limiter slider, fuel sliders, or dragging a hovered part) update immediately.
            if (_dirty || Time.unscaledTime - _lastRefreshTime >= RefreshIntervalSec)
            {
                _snapshot = CraftMechanicsCalculator.Analyze(
                    _settings.ReferenceSpeedMs,
                    _settings.InputSign,
                    _settings.Mode,
                    _forceGeometryRefresh,
                    _settings.IncludeInducedDrag);

                _dirty = false;
                _forceGeometryRefresh = false;
                _lastRefreshTime = Time.unscaledTime;
            }
        }

        private void OnRenderObject()
        {
            if (!HighLogic.LoadedSceneIsEditor || !_settings.Enabled || _snapshot == null || !_snapshot.Valid)
                return;

            if (EditorLogic.fetch != null && EditorLogic.fetch.editorScreen == EditorScreen.Crew)
                return;

            _renderer.Render3D(_snapshot, _settings);
        }

        private void OnGUI()
        {
            if (!HighLogic.LoadedSceneIsEditor || EditorLogic.fetch == null)
                return;

            if (EditorLogic.fetch.editorScreen == EditorScreen.Crew)
                return;

            Rect activeHudRect = _windowVisible ? _windowRect : Rect.zero;
            if (_settings.Enabled && _snapshot != null && _snapshot.Valid)
            {
                _renderer.DrawProjectedLabels(_settings, activeHudRect);
            }

            if (!_windowVisible)
            {
                UpdateHoverLock(false);
                return;
            }

            EnsureStyles();
            GUI.skin = HighLogic.Skin;

            _windowRect = GUILayout.Window(
                WindowId,
                _windowRect,
                DrawHudWindow,
                "Control Forces Lab",
                _windowStyle,
                GUILayout.Width(465f));

            // Keep window clamped inside screen bounds
            _windowRect.x = Mathf.Clamp(_windowRect.x, 4f, Mathf.Max(4f, Screen.width - _windowRect.width - 4f));
            _windowRect.y = Mathf.Clamp(_windowRect.y, 40f, Mathf.Max(40f, Screen.height - _windowRect.height - 4f));

            // Prevent clicks/drags on the HUD window from picking up vessel parts behind it
            Vector2 guiMouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            UpdateHoverLock(_windowRect.Contains(guiMouse));
        }

        private void EnsureStyles()
        {
            if (_stylesInitialized) return;
            _stylesInitialized = true;

            _activeBtnTex = MakeSolidTex(new Color(0.18f, 0.50f, 0.76f, 0.94f));
            _checkOnTex = MakeSolidTex(new Color(0.15f, 0.34f, 0.24f, 0.88f));
            _checkOffTex = MakeSolidTex(new Color(0.14f, 0.16f, 0.20f, 0.82f));
            _barBgTex = MakeSolidTex(new Color(0.08f, 0.10f, 0.14f, 0.92f));
            _barTransTex = MakeSolidTex(new Color(0.86f, 0.68f, 0.14f, 0.90f));
            _barPitchTex = MakeSolidTex(new Color(0.92f, 0.36f, 0.14f, 0.94f));
            _barYawTex = MakeSolidTex(new Color(0.12f, 0.66f, 0.90f, 0.94f));
            _barRollTex = MakeSolidTex(new Color(0.22f, 0.78f, 0.34f, 0.94f));

            _windowStyle = new GUIStyle(HighLogic.Skin.window)
            {
                fontSize = 14,
                fontStyle = FontStyle.Bold
            };

            _headerStyle = new GUIStyle(HighLogic.Skin.label)
            {
                fontStyle = FontStyle.Bold,
                fontSize = 14
            };

            _sectionStyle = new GUIStyle(HighLogic.Skin.label)
            {
                fontStyle = FontStyle.Bold,
                fontSize = 13
            };
            _sectionStyle.normal.textColor = new Color(0.76f, 0.90f, 1.0f, 1.0f);

            _mutedStyle = new GUIStyle(HighLogic.Skin.label)
            {
                fontSize = 12,
                wordWrap = true
            };
            _mutedStyle.normal.textColor = new Color(0.84f, 0.87f, 0.91f, 1.0f);

            _valueStyle = new GUIStyle(HighLogic.Skin.label)
            {
                fontSize = 13,
                richText = true,
                wordWrap = true
            };

            _barLabelStyle = new GUIStyle(HighLogic.Skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter
            };
            _barLabelStyle.normal.textColor = Color.white;

            _compactBtnStyle = new GUIStyle(HighLogic.Skin.button)
            {
                fontSize = 13,
                richText = true,
                padding = new RectOffset(8, 8, 5, 5)
            };

            _activeBtnStyle = new GUIStyle(_compactBtnStyle)
            {
                fontStyle = FontStyle.Bold
            };
            _activeBtnStyle.normal.background = _activeBtnTex;
            _activeBtnStyle.hover.background = _activeBtnTex;
            _activeBtnStyle.normal.textColor = Color.white;

            _checkOnStyle = new GUIStyle(HighLogic.Skin.button)
            {
                fontSize = 13,
                richText = true,
                alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(8, 6, 4, 4),
                margin = new RectOffset(2, 2, 2, 2)
            };
            _checkOnStyle.normal.background = _checkOnTex;
            _checkOnStyle.hover.background = _checkOnTex;
            _checkOnStyle.normal.textColor = new Color(0.95f, 1.0f, 0.96f, 1.0f);

            _checkOffStyle = new GUIStyle(_checkOnStyle);
            _checkOffStyle.normal.background = _checkOffTex;
            _checkOffStyle.hover.background = _checkOffTex;
            _checkOffStyle.normal.textColor = new Color(0.78f, 0.81f, 0.85f, 1.0f);
        }

        private static Texture2D MakeSolidTex(Color color)
        {
            var tex = new Texture2D(1, 1, TextureFormat.ARGB32, false);
            tex.SetPixel(0, 0, color);
            tex.Apply();
            return tex;
        }

        private bool DrawCheckOption(bool current, string label)
        {
            string glyph = current ? "<color=#55EE77>[\u2713]</color> " : "<color=#7A8490>[  ]</color> ";
            if (GUILayout.Button(glyph + label, current ? _checkOnStyle : _checkOffStyle, GUILayout.Width(212f), GUILayout.Height(26f)))
            {
                return !current;
            }
            return current;
        }

        private void DrawHudWindow(int id)
        {
            GUILayout.BeginVertical();

            // Row 1: Overlay ON/OFF + Close button
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(_settings.Enabled ? "3D Overlay: ON" : "3D Overlay: OFF",
                _settings.Enabled ? _activeBtnStyle : _compactBtnStyle, GUILayout.Height(28f), GUILayout.Width(160f)))
            {
                _settings.Enabled = !_settings.Enabled;
                MarkDirty();
            }

            GUILayout.FlexibleSpace();
            if (GUILayout.Button("X", _compactBtnStyle, GUILayout.Width(30f), GUILayout.Height(28f)))
            {
                _windowVisible = false;
                if (_toolbarButton != null) _toolbarButton.SetFalse(false);
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(5f);

            // Row 2: Display Mode switcher (Standard CoM Torque vs Alt Rear Wheel Pivot & Tail-Strike)
            GUILayout.Label("Display Mode (Pivot Axis):", _sectionStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("CoM Flight Torque",
                _settings.Mode == DisplayMode.CoMTorque ? _activeBtnStyle : _compactBtnStyle, GUILayout.Height(28f)))
            {
                _settings.Mode = DisplayMode.CoMTorque;
                MarkDirty();
            }
            if (GUILayout.Button("Rear Wheel Pivot + Tail Strike",
                _settings.Mode == DisplayMode.RearWheelPivot ? _activeBtnStyle : _compactBtnStyle, GUILayout.Height(28f)))
            {
                _settings.Mode = DisplayMode.RearWheelPivot;
                MarkDirty(forceGeometry: true);
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(5f);

            // Row 3: Control Axis Filter
            GUILayout.Label("Control Axis Filter:", _sectionStyle);
            GUILayout.BeginHorizontal();
            DrawFilterButton("All", AxisFilter.All, null);
            DrawFilterButton("Pitch", AxisFilter.Pitch, "#FF6B29");
            DrawFilterButton("Yaw", AxisFilter.Yaw, "#29C7FF");
            DrawFilterButton("Roll", AxisFilter.Roll, "#52EB6B");
            GUILayout.EndHorizontal();

            // Row 4: Input Direction Flip
            GUILayout.Space(3f);
            GUILayout.BeginHorizontal();
            string inputDesc = _settings.InputSign >= 0f
                ? "+ Input (Pitch Up / Yaw R / Roll R)"
                : "- Input (Pitch Dn / Yaw L / Roll L)";
            GUILayout.Label(inputDesc, _mutedStyle);
            if (GUILayout.Button("Flip +/-", _compactBtnStyle, GUILayout.Width(80f)))
            {
                _settings.InputSign = -_settings.InputSign;
                MarkDirty();
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(5f);

            // Row 5: Reference Airspeed & Arrow Scale sliders
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Ref Airspeed (Kerbin SL): {_settings.ReferenceSpeedMs:F0} m/s", _mutedStyle, GUILayout.Width(235f));
            float newSpeed = GUILayout.HorizontalSlider(_settings.ReferenceSpeedMs, 30f, 300f);
            if (Mathf.Abs(newSpeed - _settings.ReferenceSpeedMs) > 0.5f)
            {
                _settings.ReferenceSpeedMs = Mathf.Round(newSpeed);
                MarkDirty();
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label($"Arrow Scale: {_settings.ArrowScale:F1}x", _mutedStyle, GUILayout.Width(135f));
            _settings.ArrowScale = GUILayout.HorizontalSlider(_settings.ArrowScale, 0.5f, 2.0f);
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);

            // Row 6: Clean two-column display option checkboxes (avoids KSP HighLogic.Skin.toggle LED overlap)
            GUILayout.BeginHorizontal();
            _settings.ShowLeverLines = DrawCheckOption(_settings.ShowLeverLines, "Lever Lines");
            _settings.ShowNetTranslation = DrawCheckOption(_settings.ShowNetTranslation, "Net Trans. Force");
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            _settings.ShowInstantaneousPivot = DrawCheckOption(_settings.ShowInstantaneousPivot, "Instantaneous Pivot");
            _settings.Show3DLabels = DrawCheckOption(_settings.Show3DLabels, "3D Labels");
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            _settings.ShowXRayThroughCraft = DrawCheckOption(_settings.ShowXRayThroughCraft, "X-Ray Through Hull");
            bool newInducedDrag = DrawCheckOption(_settings.IncludeInducedDrag, "Include Aft Drag");
            if (newInducedDrag != _settings.IncludeInducedDrag)
            {
                _settings.IncludeInducedDrag = newInducedDrag;
                MarkDirty();
            }
            GUILayout.EndHorizontal();

            if (_settings.Show3DLabels && _settings.ShowLeverLines)
            {
                GUILayout.BeginHorizontal();
                _settings.ShowLeverLengthLabels = DrawCheckOption(_settings.ShowLeverLengthLabels, "Lever Distance (r)");
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }

            GUILayout.Space(6f);

            // Physics readout section
            if (_snapshot == null || !_snapshot.Valid)
            {
                GUILayout.Label(_snapshot != null && !string.IsNullOrEmpty(_snapshot.StatusMessage)
                    ? _snapshot.StatusMessage
                    : "Build a craft to inspect control forces and torque.", _mutedStyle);
            }
            else
            {
                if (_settings.Mode == DisplayMode.CoMTorque)
                {
                    DrawCoMTorqueReadout(_snapshot);
                }
                else
                {
                    DrawRearWheelPivotReadout(_snapshot);
                }

                GUILayout.Space(4f);
                DrawSurfaceBreakdownToggle(_snapshot);
            }

            GUILayout.EndVertical();
            GUI.DragWindow(new Rect(0f, 0f, 10000f, 24f));
        }

        private void DrawFilterButton(string label, AxisFilter filter, string dotHex)
        {
            string text = string.IsNullOrEmpty(dotHex)
                ? label
                : $"<color={dotHex}>\u25CF</color> {label}";
            if (GUILayout.Button(text, _settings.Filter == filter ? _activeBtnStyle : _compactBtnStyle, GUILayout.Height(26f)))
            {
                _settings.Filter = filter;
                MarkDirty();
            }
        }

        private void DrawCoMTorqueReadout(VesselMechanicsSnapshot s)
        {
            GUILayout.Label($"Craft Mass: {s.TotalMassTonnes:F2} t   |   Control Surfaces: {s.Surfaces.Count}", _headerStyle);
            GUILayout.Space(3f);

            // Column headers
            GUILayout.BeginHorizontal();
            GUILayout.Label("Axis", _sectionStyle, GUILayout.Width(58f));
            GUILayout.Label("Torque \u03C4", _sectionStyle, GUILayout.Width(84f));
            GUILayout.Label("Inertia I", _sectionStyle, GUILayout.Width(78f));
            GUILayout.Label("Accel \u03B1", _sectionStyle, GUILayout.Width(82f));
            GUILayout.Label("Net Trans. F", _sectionStyle);
            GUILayout.EndHorizontal();

            DrawAxisRow(s.PitchAggregate, "Pitch", "#FF6B29");
            DrawAxisRow(s.YawAggregate, "Yaw", "#29C7FF");
            DrawAxisRow(s.RollAggregate, "Roll", "#52EB6B");

            GUILayout.Space(6f);
            GUILayout.Label("Torque : Translation Balance  (Rotation vs. Net Push):", _sectionStyle);
            DrawTorqueTranslationBarRow(s.PitchAggregate, "Pitch", "#FF6B29", _barPitchTex);
            DrawTorqueTranslationBarRow(s.YawAggregate, "Yaw", "#29C7FF", _barYawTex);
            DrawTorqueTranslationBarRow(s.RollAggregate, "Roll", "#52EB6B", _barRollTex);

            GUILayout.Space(4f);
            string dragNote = _settings.IncludeInducedDrag
                ? "Includes aft drag from flap deflection."
                : "Perpendicular lift/sideforce only (toggle 'Include Aft Drag' to add flap drag).";
            GUILayout.Label(
                "Bar: rotational (\u03B1\u00B7k_g) vs. linear (F/M) accel. \u03C4/F = kN\u00B7m per kN (\u221E = pure couple). " + dragNote,
                _mutedStyle);
        }

        private void DrawTorqueTranslationBarRow(AxisAggregate agg, string label, string hexColor, Texture2D rotFillTex)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"<color={hexColor}><b>{label}</b></color>", _valueStyle, GUILayout.Width(52f));

            Rect barRect = GUILayoutUtility.GetRect(210f, 18f, GUILayout.Width(210f), GUILayout.Height(18f));
            barRect.y += 2f;
            GUI.DrawTexture(barRect, _barBgTex);

            string ratioText;
            if (agg.ContributingSurfaces == 0)
            {
                DrawShadowedBarText(barRect, "No active surfaces");
                ratioText = "<color=#99A2AD>\u2014</color>";
            }
            else
            {
                float rotShare = Mathf.Clamp01(agg.RotationShare);
                float rotW = Mathf.Round(barRect.width * rotShare);
                float transW = barRect.width - rotW;

                if (rotW > 0.5f)
                    GUI.DrawTexture(new Rect(barRect.x, barRect.y, rotW, barRect.height), rotFillTex);
                if (transW > 0.5f)
                    GUI.DrawTexture(new Rect(barRect.x + rotW, barRect.y, transW, barRect.height), _barTransTex);
                if (rotW > 1.5f && transW > 1.5f)
                    GUI.DrawTexture(new Rect(barRect.x + rotW - 1f, barRect.y, 2f, barRect.height), Texture2D.whiteTexture);

                int rotPct = Mathf.RoundToInt(rotShare * 100f);
                int transPct = 100 - rotPct;
                string barText = float.IsPositiveInfinity(agg.TorqueToForceRatio)
                    ? "100% Pure Couple"
                    : $"{rotPct}% Rot  |  {transPct}% Trans";
                DrawShadowedBarText(barRect, barText);

                if (float.IsPositiveInfinity(agg.TorqueToForceRatio))
                {
                    ratioText = "<color=#66EE88><b>\u221E (Pure Couple)</b></color>";
                }
                else if (Mathf.Abs(agg.AxisTorque) < 1e-4f)
                {
                    ratioText = "<color=#FFE666>0.0 m (Trans.)</color>";
                }
                else
                {
                    ratioText = $"\u03C4/F = <b>{agg.TorqueToForceRatio:F1} m</b>";
                }
            }

            GUILayout.Space(6f);
            GUILayout.Label(ratioText, _valueStyle);
            GUILayout.EndHorizontal();
        }

        private void DrawShadowedBarText(Rect rect, string text)
        {
            Color prev = GUI.contentColor;
            GUI.contentColor = new Color(0f, 0f, 0f, 0.85f);
            GUI.Label(new Rect(rect.x + 1f, rect.y + 1f, rect.width, rect.height), text, _barLabelStyle);
            GUI.contentColor = Color.white;
            GUI.Label(rect, text, _barLabelStyle);
            GUI.contentColor = prev;
        }

        private void DrawAxisRow(AxisAggregate agg, string label, string hexColor)
        {
            float alphaDeg = agg.AngularAccelRad * Mathf.Rad2Deg;
            string netText;
            if (agg.ContributingSurfaces == 0)
            {
                netText = "<color=#99A2AD>none</color>";
            }
            else if (!agg.HasSignificantNetTranslation)
            {
                netText = "<color=#66EE88>0 (couple)</color>";
            }
            else
            {
                netText = $"<color=#FFE666>{agg.NetForceMagnitude:F1} kN</color>";
            }

            GUILayout.BeginHorizontal();
            GUILayout.Label($"<color={hexColor}><b>{label}</b></color>", _valueStyle, GUILayout.Width(58f));
            GUILayout.Label($"{agg.AxisTorque:F1}", _valueStyle, GUILayout.Width(84f));
            GUILayout.Label($"{agg.MomentOfInertia:F1}", _valueStyle, GUILayout.Width(78f));
            GUILayout.Label($"{alphaDeg:F0}\u00B0/s\u00B2", _valueStyle, GUILayout.Width(82f));
            GUILayout.Label(netText, _valueStyle);
            GUILayout.EndHorizontal();
        }

        private void DrawRearWheelPivotReadout(VesselMechanicsSnapshot s)
        {
            TailStrikeAnalysis ts = s.TailStrike;

            if (!ts.HasWheels || !ts.HasRearPivot)
            {
                GUILayout.Label("<color=#FFCC55><b>No landing gear wheels detected.</b></color>", _valueStyle);
                GUILayout.Label("Attach landing gear wheels to visualize the rear-wheel takeoff rotation axis and tail-strike angle.", _mutedStyle);
                return;
            }

            if (ts.AnyWheelRetracted)
            {
                GUILayout.Label("<color=#FFCC55>Warning: One or more landing gear are retracted — deploy them in the editor for accurate ground contact.</color>", _valueStyle);
            }

            if (ts.RearWheelsAheadOfCoM)
            {
                GUILayout.Label("<color=#FF8866>Note: Rear-most wheels are ahead of CoM (tail-heavy on gear).</color>", _valueStyle);
            }

            // 1. Tail-Strike Clearance readout
            GUILayout.Label("Tail-Strike Clearance (from Rear Wheel Contact):", _sectionStyle);
            if (ts.HasTailStrikePoint)
            {
                string angleColor = ts.TailStrikeAngleDeg < 8f ? "#FF5555"
                    : (ts.TailStrikeAngleDeg < 15f ? "#FFCC44" : "#55EE77");
                string verdict = ts.TailStrikeAngleDeg < 8f ? "HIGH RISK"
                    : (ts.TailStrikeAngleDeg < 15f ? "CAUTION" : "GOOD CLEARANCE");

                GUILayout.Label(
                    $"Strike Angle: <color={angleColor}><b>{ts.TailStrikeAngleDeg:F1}\u00B0 ({verdict})</b></color>",
                    _valueStyle);
                GUILayout.Label(
                    $"First Contact: {ts.TailStrikePartTitle}  (aft {ts.TailAftDistance:F2} m, height {ts.TailHeightAboveRunway:F2} m)",
                    _mutedStyle);
            }
            else
            {
                GUILayout.Label("No craft structure detected behind rear landing wheels.", _mutedStyle);
            }

            GUILayout.Space(4f);

            // 2. Seesaw / Takeoff Rotation Lever Balance about Rear Wheels
            GUILayout.Label("Takeoff Rotation Lever Balance (About Rear Wheels):", _sectionStyle);

            string comArmText = ts.CoMFwdOfPivot >= 0f
                ? $"{ts.CoMFwdOfPivot:F2} m ahead of rear wheels"
                : $"<color=#FF7755>{-ts.CoMFwdOfPivot:F2} m BEHIND rear wheels (tips back!)</color>";
            GUILayout.Label($"CoM Lever Arm (d): {comArmText}", _valueStyle);

            GUILayout.Label(
                $"Gravity Nose-Down Torque: <b>{ts.GravityNoseDownTorque:F1} kN\u00B7m</b>  (Weight {ts.GravityForceKN:F1} kN)",
                _valueStyle);

            string ctrlColor = ts.PitchControlTorqueAboutPivot > ts.GravityNoseDownTorque ? "#55EE77"
                : (ts.PitchControlTorqueAboutPivot > 0f ? "#FFCC44" : "#FF5555");
            GUILayout.Label(
                $"Pitch-Up Torque @ {s.ReferenceSpeed:F0} m/s: <color={ctrlColor}><b>{ts.PitchControlTorqueAboutPivot:F1} kN\u00B7m</b></color>",
                _valueStyle);

            GUILayout.Label(
                $"Parallel-Axis Inertia I_pivot: <b>{ts.PivotMomentOfInertia:F1} t\u00B7m\u00B2</b>  (I_CoM {s.InertiaPitch:F1} + M\u00B7d\u00B2)",
                _valueStyle);

            string vrText;
            if (ts.GravityNoseDownTorque <= 0f)
                vrText = "<color=#FF7755>0 m/s (already tail-heavy)</color>";
            else if (float.IsNaN(ts.EstimatedRotationSpeed) || float.IsInfinity(ts.EstimatedRotationSpeed))
                vrText = "<color=#FF5555>Cannot rotate (check elevator & gear placement!)</color>";
            else
                vrText = $"<b>~{ts.EstimatedRotationSpeed:F0} m/s</b>";

            GUILayout.Label($"Est. Rotation Speed V_R*: {vrText}", _valueStyle);
            GUILayout.Label("*Control surface torque vs weight torque about rear wheels (neglects static wing lift & engine thrust offset).", _mutedStyle);
        }

        private void DrawSurfaceBreakdownToggle(VesselMechanicsSnapshot s)
        {
            string toggleLabel = _showSurfaceBreakdown
                ? $"\u25BC Hide Control Surfaces ({s.Surfaces.Count})"
                : $"\u25B6 Show Control Surfaces ({s.Surfaces.Count})";

            if (GUILayout.Button(toggleLabel, _compactBtnStyle))
            {
                _showSurfaceBreakdown = !_showSurfaceBreakdown;
            }

            if (!_showSurfaceBreakdown || s.Surfaces.Count == 0)
                return;

            _surfaceScrollPos = GUILayout.BeginScrollView(_surfaceScrollPos, GUILayout.Height(Mathf.Min(185f, 28f + s.Surfaces.Count * 24f)));
            for (int i = 0; i < s.Surfaces.Count; i++)
            {
                SurfaceForceSample sf = s.Surfaces[i];
                string flags =
                    (sf.PitchEnabled ? "<color=#FF6B29>P</color>" : "<color=#555>P</color>") + " " +
                    (sf.YawEnabled ? "<color=#29C7FF>Y</color>" : "<color=#555>Y</color>") + " " +
                    (sf.RollEnabled ? "<color=#52EB6B>R</color>" : "<color=#555>R</color>");

                float fMag;
                float tVal;
                if (_settings.Filter == AxisFilter.Pitch)
                {
                    fMag = sf.PitchForce.magnitude; tVal = sf.PitchTorque;
                }
                else if (_settings.Filter == AxisFilter.Yaw)
                {
                    fMag = sf.YawForce.magnitude; tVal = sf.YawTorque;
                }
                else if (_settings.Filter == AxisFilter.Roll)
                {
                    fMag = sf.RollForce.magnitude; tVal = sf.RollTorque;
                }
                else
                {
                    fMag = Mathf.Max(sf.PitchForce.magnitude, Mathf.Max(sf.YawForce.magnitude, sf.RollForce.magnitude));
                    tVal = Mathf.Max(Mathf.Abs(sf.PitchTorque), Mathf.Max(Mathf.Abs(sf.YawTorque), Mathf.Abs(sf.RollTorque)));
                }

                string shortName = sf.PartTitle.Length > 20 ? sf.PartTitle.Substring(0, 19) + "\u2026" : sf.PartTitle;
                GUILayout.BeginHorizontal();
                GUILayout.Label(shortName, _mutedStyle, GUILayout.Width(145f));
                GUILayout.Label(flags, _valueStyle, GUILayout.Width(50f));
                GUILayout.Label($"r={sf.LeverArmLength:F1}m", _mutedStyle, GUILayout.Width(64f));
                GUILayout.Label($"F={fMag:F1}", _mutedStyle, GUILayout.Width(66f));
                GUILayout.Label($"\u03C4={tVal:F1}", _mutedStyle);
                GUILayout.EndHorizontal();
            }
            GUILayout.EndScrollView();
        }

        /// <summary>
        /// Procedurally builds a crisp 38x38 KSP AppLauncher toolbar icon depicting a lever beam,
        /// fulcrum triangle, and force arrows so the mod requires zero external image assets.
        /// </summary>
        private static Texture2D BuildToolbarIcon()
        {
            const int size = 38;
            var tex = new Texture2D(size, size, TextureFormat.ARGB32, false);
            var bg = new Color(0.10f, 0.14f, 0.20f, 0.92f);
            var border = new Color(0.32f, 0.56f, 0.78f, 1.0f);
            var lever = new Color(0.92f, 0.95f, 1.0f, 1.0f);
            var fulcrum = new Color(0.25f, 0.95f, 0.88f, 1.0f);
            var arrowOrange = LabColors.Pitch;
            var arrowGreen = LabColors.Roll;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    // Rounded square background
                    bool isCorner = (x < 2 || x >= size - 2) && (y < 2 || y >= size - 2);
                    if (isCorner)
                    {
                        tex.SetPixel(x, y, Color.clear);
                        continue;
                    }

                    bool isBorder = x == 1 || x == size - 2 || y == 1 || y == size - 2;
                    Color c = isBorder ? border : bg;

                    // Fulcrum triangle centered at x=19, y=8..16
                    if (y >= 8 && y <= 16)
                    {
                        int halfW = (16 - y) * 5 / 8;
                        if (Mathf.Abs(x - 19) <= halfW)
                            c = fulcrum;
                    }

                    // Lever beam at y=17..19, x=6..31
                    if (y >= 17 && y <= 19 && x >= 6 && x <= 31)
                        c = lever;

                    // Left downward orange force arrow at x=9..11, y=21..31
                    if (x >= 9 && x <= 11 && y >= 23 && y <= 31)
                        c = arrowOrange;
                    if (y >= 20 && y <= 24 && Mathf.Abs(x - 10) <= (y - 20))
                        c = arrowOrange;

                    // Right upward green force arrow at x=27..29, y=21..31
                    if (x >= 27 && x <= 29 && y >= 21 && y <= 29)
                        c = arrowGreen;
                    if (y >= 28 && y <= 32 && Mathf.Abs(x - 28) <= (32 - y))
                        c = arrowGreen;

                    tex.SetPixel(x, y, c);
                }
            }

            tex.Apply();
            return tex;
        }
    }
}
