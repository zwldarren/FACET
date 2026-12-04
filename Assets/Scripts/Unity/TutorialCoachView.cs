using System;
using System.Collections.Generic;
using Facet.Core;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Facet.Game
{
    /// <summary>
    /// The coach: how a coached lesson (<see cref="TutorialScript.Coached"/>, the tutorial levels) is taught. One
    /// big popup set down beside what the line is about says it, the rest of the screen is dimmed so the boxed
    /// places are the only bright ones, and it says the current line - a heading, the sentence, and a button when the
    /// line is something to read or the wave to call - and a pulsing box is drawn around everything the line is
    /// about, on the map (the Core, the gate, an ore patch, a layout) or on the HUD (a bar key, the coin
    /// readout, a row of the status card). The HUD hides what the lesson has not reached yet
    /// (<c>HudView.ApplyCoachConcealment</c>); this view never touches the HUD's panels, it only asks the HUD
    /// where they are (<see cref="HudView.TryFocusRect"/>).
    ///
    /// It reads <see cref="TutorialState"/> and writes nothing to the world but the two requests a player makes
    /// - "next" and "start the wave" - which land on the next tick like every other request, so the lesson is
    /// the simulation's and this is only its voice. A map whose lesson is not coached (Quarry) draws nothing.
    /// </summary>
    public sealed class TutorialCoachView : MonoBehaviour
    {
        private SimWorld _world;
        private HudView _hud;
        private Camera _camera;
        private Palette _palette;
        private Action _onNextMap;
        private Func<bool> _hasNextMap;

        private RectTransform _canvasRoot;
        private RectTransform _panel;
        private HudBox _panelBack;
        private static readonly Color CardShadow = new Color(0.62f, 0.64f, 0.68f, 1f);
        private HudBorder _panelFrame;
        private HudText _counter;
        private HudText _title;
        private HudText _body;
        private HudText _hint;
        private HudButton _button;
        private Action _buttonAction;

        private readonly List<FocusBox> _boxes = new List<FocusBox>();

        /// <summary>The looping machine picture a line with <see cref="TutorialFocus.Demo"/> shows, and the item
        /// pictures it draws with.</summary>
        private HudIcons _icons;
        private MachineDemo _demo;

        /// <summary>This line's boxes before they are merged: two subjects that overlap - a blueprint and the
        /// target tile inside it - are one place on screen, and two frames around one place read as a
        /// doubled border rather than as two facts.</summary>
        private readonly List<Rect> _merges = new List<Rect>();

        /// <summary>The dimming laid over everything the line is not about: a set of dark strips that tile the
        /// screen around the boxes, so the boxed places are the only bright ones. Pooled, like the boxes.</summary>
        private readonly List<HudBox> _shades = new List<HudBox>();

        /// <summary>This frame's boxed places in screen pixels: the rects their frames are drawn on and the holes the
        /// dimming leaves, so the popup's placement and the dimming's edges stand on the same numbers the frames
        /// do.</summary>
        private readonly List<Rect> _focusRects = new List<Rect>();

        /// <summary>The little mouse acting out the line's <see cref="TutorialTask.Gesture"/>.</summary>
        private readonly TutorialGestureCue _cue = new TutorialGestureCue();

        /// <summary>The turrets standing now, and the one built last: where a feed line with no blueprint drags
        /// to - "load the turret you just placed" - since the player chose its tile.</summary>
        private HashSet<Int2> _turrets = new HashSet<Int2>();
        private HashSet<Int2> _turretsNow = new HashSet<Int2>();
        private Int2 _newestTurret;
        private bool _hasNewestTurret;

        // Keep cell coordinates, so camera movement still updates the screen-space cue.
        private readonly List<Int2> _feedRoute = new List<Int2>();
        private TutorialTask _feedTask;
        private bool _hasFeedTask;
        private int _feedTick = -1;
        private Int2 _feedTurret;

        /// <summary>Which half of a line the cue is acting out - 1, picking the building up from the bar; 2, using
        /// it on the map - and since when, so each half starts its loop from the beginning.</summary>
        private int _cuePhase;
        private int _cueLine = -1;
        private float _cueSince;
        private readonly List<Vector2> _cuePath = new List<Vector2>();

        /// <summary>The line on screen, so the hint's clock restarts when it changes. A ticked line goes
        /// straight to the next one: no "done" flash in between.</summary>
        private int _shownIndex = -1;
        private string _shownKey;
        private float _lineSince;

        /// <summary>Reactive Sink tip: shown once per run when enemies are on the map, a Cutter's spare
        /// exit is jammed, its other exit feeds a Turret, and that Turret has run out of ammo as a result.</summary>
        private bool _sinkTipDismissed;
        private bool _sinkTipActive;
        private Int2 _sinkTipCutterCell;
        private Dir _sinkTipCutterDir;
        private Int2 _sinkTipTurretCell;

        // ---------------------------------------------------------------- the look, in design units at 720p

        private const float TitleSize = 26f;
        private const float BodySize = 19f;
        private const float Inset = 22f;
        private const float MaxWidth = HudLayout.StatusWidth;
        private const float ButtonHeight = 40f;
        private const float ButtonWidth = 200f;

        /// <summary>How long a line waits before its hint appears: long enough not to talk over a player who
        /// is already doing it.</summary>
        private const float HintSeconds = 10f;

        /// <summary>How soon a low-funds rescue hint appears when the player cannot afford the required building.</summary>
        private const float LowFundsHintSeconds = 4f;

        /// <summary>The breathing room around a boxed thing, in screen pixels at 720p.</summary>
        private const float BoxPad = 12f;

        /// <summary>How fast the overlay breathes, in radians per second: one rate for the popup's frame and for every
        /// focus box, so they brighten together. Two pulses on one screen at different rates - which is what a box at
        /// this rate and a popup at another was - is the thing the eye cannot stop noticing.</summary>
        private const float PulseSpeed = 5f;

        /// <summary>How far outside its pad the frame stands, in pixels at 720p, so its strokes never touch the
        /// subject they point at.
        ///
        /// A constant, not a breath: the frame used to grow and shrink a couple of pixels, and every pixel of that
        /// move re-rasterised a one-pixel dash. A thin translucent line that moves by a fraction of its own width
        /// every frame twinkles at the frame rate rather than at the pulse's, which read as the dashes and the corners
        /// blinking out of step. What moves now is the ink, which cannot alias.</summary>
        private const float BoxClearance = 3f;

        /// <summary>How far a corner bracket reaches along the box, in pixels at 720p: the solid part of the
        /// frame, and what makes the box read at a glance before the eye has followed an edge.</summary>
        private const float BracketArm = 20f;

        /// <summary>The dashed run between two brackets - dash and gap, in pixels at 720p. The run is
        /// redivided to fill its side evenly, so these are proportions rather than exact lengths.</summary>
        private const float DashLength = 12f;
        private const float DashGap = 9f;

        /// <summary>The most dashes one side will ever take, so a box around half the screen costs a bounded
        /// number of quads: past this the dashes lengthen instead of multiplying.</summary>
        private const int MaxDashes = 16;

        private static readonly bool BracketsOnly = true;

        /// <summary>The boxes' colour: a hot orange that nothing else on screen uses - not the HUD's warm
        /// accent, not the cyan of the tiles to click, not an ore.</summary>
        private static readonly Color BoxColour = new Color(1f, 0.38f, 0.05f, 1f);

        /// <summary>How dark the dimming is over everything outside the boxes.
        ///
        /// Warm ink rather than black: the map is a warm paper, and a neutral black laid over it turns that
        /// paper grey - the one thing the dimming must not do, since what the boxes hold up is the map. The
        /// same brown-black the HUD's own shadows are mixed from, at a weight that still leaves the unboxed
        /// half of the screen readable enough to move the camera by.</summary>
        private const float ShadeAlpha = 0.60f;
        private static readonly Color ShadeColour = new Color(0.075f, 0.058f, 0.045f, 1f);

        public void Initialize(SimWorld world, HudView hud, Camera camera, Palette palette,
            Action onNextMap = null, Func<bool> hasNextMap = null)
        {
            _feedRoute.Clear();
            _hasFeedTask = false;
            _feedTick = -1;
            _hasNewestTurret = false;
            _turrets.Clear();
            _turretsNow.Clear();
            _world = world;
            _hud = hud;
            _camera = camera;
            _palette = palette;
            _onNextMap = onNextMap;
            _hasNextMap = hasNextMap;

            if (_canvasRoot == null) BuildCanvas();
            if (_hud != null) _hud.ClaimPointer(_panel);

            _shownIndex = -1;
            _shownKey = null;
            _sinkTipDismissed = false;
            _sinkTipActive = false;
            _turrets.Clear();
            _hasNewestTurret = false;
        }

        private void OnEnable()
        {
            if (_canvasRoot != null) _canvasRoot.gameObject.SetActive(true);
        }

        /// <summary>Stood down with the HUD while a menu holds the run, so the popup never floats over the title.</summary>
        private void OnDisable()
        {
            if (_canvasRoot != null) _canvasRoot.gameObject.SetActive(false);
        }

        private void LateUpdate()
        {
            if (_world == null || _canvasRoot == null) return;

            // The map's own coached lesson while active, else any active research lesson; fall back to the
            // map's coached flag for end-of-run victory/defeat cards.
            bool mapLesson = _world.Tutorial.Coached;
            TutorialState tutorial = (mapLesson && !_world.Tutorial.Complete)
                ? _world.Tutorial
                : _world.Research.Lesson ?? (mapLesson ? _world.Tutorial : null);
            bool activeLesson = tutorial != null && !tutorial.Complete;
            bool blockingCard = activeLesson && tutorial.CanAcknowledge;
            float scale = HudLayout.Scale(Screen.height);

            if (!blockingCard && _world.Status == GameStatus.Playing)
            {
                if (TryShowSinkTip(scale))
                {
                    ReadSinkTipKeys();
                    return;
                }
            }

            if (tutorial == null || (!mapLesson && _world.Status != GameStatus.Playing))
            {
                Hide();
                return;
            }

            ReadKeys(tutorial);

            // A finished lesson, a won map or a lost one each get their own last word; otherwise the current line.
            if (_world.Status == GameStatus.Won)
            {
                bool hasNext = _hasNextMap != null && _hasNextMap();
                ShowEnd("MAP CLEARED",
                    hasNext ? "You held the Core! Ready for the next challenge."
                            : "You held the Core and cleared the campaign!",
                    hasNext ? "NEXT MAP  ·  N" : "PLAY AGAIN  ·  R",
                    hasNext ? _onNextMap : _world.RequestRestart,
                    scale);
            }
            else if (_world.Status == GameStatus.Lost)
            {
                if (_world.CanRetryWave)
                    ShowEnd("THE CORE FELL",
                        LossDiagnosis() + "\nYour buildings and belts stay put when you retry.",
                        "RETRY WAVE  ·  ENTER", _world.RequestRetryWave, scale);
                else
                    ShowEnd("THE CORE FELL", LossDiagnosis(), "TRY AGAIN  ·  R", _world.RequestRestart, scale);
            }
            else
            {
                ShowLine(tutorial, scale);
            }
        }

        // ---------------------------------------------------------------- input

        /// <summary>Enter is "next" on a popup. N is the game's own wave key, which the world already hears.</summary>
        private void ReadKeys(TutorialState tutorial)
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null) return;

            bool enter = keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame;
            if (enter && _world.Status == GameStatus.Lost && _world.CanRetryWave)
            {
                _world.RequestRetryWave();
                return;
            }
            if (enter && tutorial.CanAcknowledge) _world.RequestTutorialNext();
        }

        private void ReadSinkTipKeys()
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null) return;
            if (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame)
            {
                _sinkTipDismissed = true;
                _sinkTipActive = false;
            }
        }

        /// <summary>When enemies are on the map, a Cutter's spare exit is jammed, its other exit feeds a
        /// Turret, and that Turret has run out of ammo because of the jam, surface a contextual Sink tip.</summary>
        private bool TryShowSinkTip(float scale)
        {
            if (_sinkTipDismissed) return false;
            if (!_world.IsUnlocked(BuildKind.Sink)) return false;
            if (_world.Machines.CountOf(BuildKind.Sink) > 0)
            {
                _sinkTipDismissed = true;
                _sinkTipActive = false;
                return false;
            }
            if (!_sinkTipActive)
            {
                if (!SinkHint.TryFindStarvedCutterTurret(_world,
                        out _sinkTipCutterCell, out _sinkTipCutterDir, out _sinkTipTurretCell))
                    return false;
                _sinkTipActive = true;
            }

            _buttonAction = () =>
            {
                _sinkTipDismissed = true;
                _sinkTipActive = false;
            };

            string sinkKey = HotkeyOf(BuildKind.Sink);
            string keyText = string.IsNullOrEmpty(sinkKey) ? "SINK" : "key " + sinkKey + " (SINK)";
            string body = "Your Turret ran out of ammo because a Cutter's spare exit is backed up.\n" +
                          "Place " + keyText + " on the spare exit to destroy unwanted halves so ammo keeps flowing.";

            _focusRects.Clear();
            _merges.Clear();

            if (_world.Machines.Has(_sinkTipCutterCell)
                && MachineFootprint.TrySecond(BehaviorKind.Cutter, _sinkTipCutterCell, _sinkTipCutterDir, out Int2 second))
            {
                int minX = Math.Min(_sinkTipCutterCell.X, second.X);
                int minY = Math.Min(_sinkTipCutterCell.Y, second.Y);
                int maxX = Math.Max(_sinkTipCutterCell.X, second.X);
                int maxY = Math.Max(_sinkTipCutterCell.Y, second.Y);
                if (WorldRect(minX, minY, maxX - minX + 1, maxY - minY + 1, out Rect cutterRect))
                    _merges.Add(OnScreen(Grow(cutterRect, BoxPad * scale)));
            }

            if (_world.Machines.Has(_sinkTipTurretCell)
                && WorldRect(_sinkTipTurretCell.X, _sinkTipTurretCell.Y, 1, 1, out Rect turretRect))
            {
                _merges.Add(OnScreen(Grow(turretRect, BoxPad * scale)));
            }

            if (_hud != null && _hud.TryFocusRect(TutorialFocus.BarTile, BuildKind.Sink, out Rect barRect))
                _merges.Add(OnScreen(Grow(barRect, BoxPad * scale)));

            MergeOverlapping(_merges);
            float wave = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * PulseSpeed);
            int used = 0;
            for (int i = 0; i < _merges.Count; i++)
            {
                Rect rect = OnScreen(Grow(_merges[i], BoxClearance * scale));
                _focusRects.Add(rect);

                FocusBox box = BoxAt(used++);
                box.Root.gameObject.SetActive(true);
                box.Root.anchorMin = box.Root.anchorMax = Vector2.zero;
                box.Root.pivot = Vector2.zero;
                box.Root.anchoredPosition = rect.position;
                box.Root.sizeDelta = rect.size;

                Color colour = _palette.SpawnMarker;
                float pulse = 0.68f + 0.32f * wave;
                int pieces = PlaceFrame(box, rect.size, Mathf.Max(3f, 3f * scale), scale,
                    WithAlpha(colour, pulse));
                box.HideFrom(pieces);
                box.Wash.Set(WithAlpha(_palette.HudAccent, 0.22f * pulse));
            }
            HideBoxesFrom(used);

            Fill("TIP", "Turret Out of Ammo - Build a Sink", body, null, "GOT IT  ·  Enter",
                scale, _palette.BeltBlocked, BuildKind.Sink);
            LayoutShade(null);
            _cue.Hide();
            return true;
        }

        private string HotkeyOf(BuildKind kind)
        {
            if (_world == null) return null;
            int count = _world.BarCount;
            for (int i = 0; i < count; i++)
            {
                if (_world.BarKindAt(i) == kind) return BuildInput.HotkeyLabel(i + 1);
            }
            return null;
        }

        private void PressButton() => _buttonAction?.Invoke();

        // ---------------------------------------------------------------- the popup

        private void ShowLine(TutorialState tutorial, float scale)
        {
            int index = tutorial.StepsCompleted;

            if (tutorial.Complete)
            {
                Hide();
                return;
            }

            TutorialTask task = tutorial.Current;
            string key = "line" + tutorial.GetHashCode() + ":" + index;
            if (key != _shownKey)
            {
                _shownKey = key;
                _shownIndex = index;
                _lineSince = Time.unscaledTime;
            }

            string button = null;
            _buttonAction = null;

            if (task.Step == TutorialStep.Acknowledge)
            {
                button = tutorial.Count == 1
                    ? "GOT IT  ·  Enter"
                    : index == tutorial.Count - 1 ? "FINISH  ·  Enter" : "NEXT  ·  Enter";
                _buttonAction = _world.RequestTutorialNext;
            }
            else if (task.Step == TutorialStep.AnyTurretHoldsWaveShape)
            {
                button = "GOT IT  ·  Enter";
                _buttonAction = _world.RequestTutorialNext;
            }
            else if (task.Step == TutorialStep.StartWave)
            {
                button = "START WAVE  ·  N";
                _buttonAction = _world.RequestNextWave;
            }

            float elapsed = Time.unscaledTime - _lineSince;
            BuildKind building = LineBuilding(task);
            string hint = ResolveHint(task, building, elapsed);
            string counter = tutorial.Count > 1
                ? "STEP " + (index + 1).ToString("00") + " / " + tutorial.Count.ToString("00")
                : null;
            BuildKind? demo = HasFocus(task, TutorialFocus.Demo) && MachineDemo.Covers(building)
                ? building
                : (BuildKind?)null;
            TrackTurrets();
            PrepareFeedRoute(task);
            LayoutBoxes(task, scale, done: false);
            Fill(counter, WithHotkey(task.Title, task), WithHotkey(task.Text, task), hint, button,
                scale, _palette.HudAccent, demo);

            // Combat lines are never dimmed: the player has to see the enemies wherever they walk. A
            // lesson without the spotlight is never dimmed.
            bool dim = tutorial.Spotlight
                && task.Step != TutorialStep.ClearWave
                && task.Step != TutorialStep.ClearedWave;
            LayoutShade(dim ? _focusRects : null);
            ShowGesture(task, scale);
        }

        private string ResolveHint(TutorialTask task, BuildKind building, float elapsed)
        {
            if (elapsed >= LowFundsHintSeconds && NeedsFundsHint(task.Step) &&
                _world.Content.TryMachine(building, out MachineDef def) &&
                _world.Economy.Shapes < def.Cost)
            {
                return "Need " + def.Cost + " shapes (have " + _world.Economy.Shapes +
                       ") - drag a belt from ORE into the CORE to earn more.";
            }

            if (!string.IsNullOrEmpty(task.Hint) && elapsed >= HintSeconds)
                return WithHotkey(task.Hint, task);

            return null;
        }

        private static bool NeedsFundsHint(TutorialStep step)
            => step == TutorialStep.PlaceTurret
               || step == TutorialStep.PlaceTurretAtTarget
               || step == TutorialStep.TurretCount
               || step == TutorialStep.TurretCoveringTarget
               || step == TutorialStep.PlaceCutter
               || step == TutorialStep.PlaceCutterTurrets
               || step == TutorialStep.PlaceRotator
               || step == TutorialStep.PlaceBuilding
               || step == TutorialStep.AnyTurretHoldsWaveShape;

        private string LossDiagnosis()
        {
            _world.Machines.CountStalled(out int stalled);
            if (stalled > 0)
                return "A machine stalled - connect both exits (send spare halves into a Sink).";

            if (_world.Enemies.ResistedHits > _world.Enemies.MatchedHits && _world.Enemies.ResistedHits > 0)
                return "Wrong ammo shape deals reduced damage. Match the wave shapes at top-left.";

            _world.Machines.CountTurrets(out int total, out int armed);
            if (total == 0)
                return "Place turrets along the enemy road and drag belts from ore to load them.";
            if (armed < total)
                return "A turret ran out of ammo - keep its supply belt connected to ore.";

            return "Build more turrets or match the wave's weakness shape.";
        }

        private void ShowEnd(string title, string body, string button, Action action, float scale)
        {
            _buttonAction = action;
            _focusRects.Clear();
            Fill(null, title, body, null, button, scale,
                _world.Status == GameStatus.Won ? HudInk.Good(_palette) : _palette.HudWarn, null);
            HideBoxesFrom(0);
            LayoutShade(null);
            _cue.Hide();
        }

        /// <summary>Write the popup and size it to its words: the panel sits on the left, in the status card's
        /// column just under it, over the room the coached framing leaves left of the map - so it covers neither
        /// the HUD it points at nor the tiles the player has to click.</summary>
        private static bool HasFocus(TutorialTask task, TutorialFocus focus)
        {
            for (int i = 0; i < task.Focus.Length; i++)
                if (task.Focus[i] == focus) return true;
            return false;
        }

        private void Fill(string counter, string title, string body, string hint, string button, float scale,
            Color titleColour, BuildKind? demo)
        {
            _canvasRoot.gameObject.SetActive(true);
            _panel.gameObject.SetActive(true);

            float width = Mathf.Min(MaxWidth * scale, Screen.width - 2f * HudLayout.Margin * scale);
            float inner = width - Inset * 2f * scale;

            _counter.Text.fontSize = 11f * scale;
            _title.Text.fontSize = TitleSize * scale;
            _body.Text.fontSize = BodySize * scale;
            _hint.Text.fontSize = (BodySize - 3f) * scale;

            bool hasCounter = !string.IsNullOrEmpty(counter);
            _counter.Show(hasCounter);
            if (hasCounter) _counter.Set(counter, _palette.SpawnMarker);

            // White-4: the title in white capitals; a win or a loss keeps its own colour.
            _title.Set((title ?? string.Empty).ToUpperInvariant(),
                titleColour == _palette.HudAccent ? _palette.HudText : titleColour);
            _body.Set(body ?? string.Empty, _palette.HudText);
            _hint.Set(hint ?? string.Empty, HudInk.Quiet(_palette));
            _hint.Show(!string.IsNullOrEmpty(hint));

            float y = Inset * 0.6f * scale;

            if (hasCounter)
            {
                float counterHeight = Height(_counter, inner);
                Place(_counter.Rect, Inset * scale, y, inner, counterHeight);
                y += counterHeight + 2f * scale;
            }

            float titleHeight = string.IsNullOrEmpty(title) ? 0f : Height(_title, inner);
            Place(_title.Rect, Inset * scale, y, inner, titleHeight);
            y += titleHeight + (titleHeight > 0f ? 6f * scale : 0f);

            // The machine at work, between the heading and the words: the picture first, then what it means.
            if (demo.HasValue && _demo != null)
            {
                y += 4f * scale;
                _demo.Show(demo.Value, Inset * scale, y, inner, scale, _world.Content.Machine(demo.Value).Name);
                y += MachineDemo.Height * scale + 10f * scale;
            }
            else if (_demo != null)
            {
                _demo.Hide();
            }

            float bodyHeight = Height(_body, inner);
            Place(_body.Rect, Inset * scale, y, inner, bodyHeight);
            y += bodyHeight;

            if (!string.IsNullOrEmpty(hint))
            {
                y += 8f * scale;
                float hintHeight = Height(_hint, inner);
                Place(_hint.Rect, Inset * scale, y, inner, hintHeight);
                y += hintHeight;
            }

            bool hasButton = !string.IsNullOrEmpty(button);
            _button.gameObject.SetActive(hasButton);
            if (hasButton)
            {
                y += 14f * scale;
                float bw = Mathf.Min(ButtonWidth * scale, inner);
                Place(_button.Root, Inset * scale, y, bw, ButtonHeight * scale);
                _button.Label.Text.fontSize = 15f * scale;
                _button.Label.Set(button, _palette.HudPanel);

                // White-4: a white key with dark words, as in the sketch; grey under the pointer.
                Color fill = _button.Hovered ? _palette.MachineIdle : _palette.HudText;
                _button.Fill.Set(fill);
                _button.Border.Set(Color.clear);
                y += ButtonHeight * scale;
            }

            y += Inset * scale;

            // Placed by its bottom-left corner in screen pixels, the way the boxes are measured.
            _panel.anchorMin = _panel.anchorMax = Vector2.zero;
            _panel.pivot = Vector2.zero;
            _panel.anchoredPosition = ChoosePanelSpot(y, scale);
            _panel.sizeDelta = new Vector2(width, y);

            // The same slow breath the boxes pulse to, so the popup reads as the thing to look at without flashing -
            // and so the overlay has one rhythm. Two rates on one screen is what the eye cannot stop noticing.
            float breath = 0.65f + 0.35f * Mathf.Sin(Time.unscaledTime * PulseSpeed);
            _panelFrame.Set(Color.clear);
        }

        private void Hide()
        {
            if (_panel != null) _panel.gameObject.SetActive(false);
            HideBoxesFrom(0);
            LayoutShade(null);
            _cue.Hide();
        }

        // ---------------------------------------------------------------- the mouse cue

        /// <summary>Act out the line's mouse action where it has to happen. A click lands on the line's spot; a
        /// drag runs from the ore to where the run ends; a right-click lands on the target, or beside the popup
        /// when the line has none. A line whose spot is not on screen shows no mouse.</summary>
        private void ShowGesture(TutorialTask task, float scale)
        {
            TrackTurrets();

            TutorialGesture kind = task.Gesture;
            _cuePath.Clear();

            // First things first: a line done with a building the player is not holding yet points at that
            // building's key in the bar; once it is in hand, the cue moves on to the map.
            BuildKind? tool = kind == TutorialGesture.None ? null : NeededTool(task);
            bool pickUp = tool.HasValue && _world.SelectedKind != tool &&
                          _hud != null && _hud.TryFocusRect(TutorialFocus.BarTile, tool.Value, out _);
            int phase = pickUp ? 1 : 2;
            if (phase != _cuePhase || _shownIndex != _cueLine)
            {
                _cuePhase = phase;
                _cueLine = _shownIndex;
                _cueSince = Time.unscaledTime;
            }

            if (pickUp)
            {
                _hud.TryFocusRect(TutorialFocus.BarTile, tool.Value, out Rect keyRect);
                _cuePath.Add(keyRect.center);
                _cue.Show(TutorialGesture.Click, _cuePath, scale, Time.unscaledTime - _cueSince);
                return;
            }

            switch (kind)
            {
                case TutorialGesture.Click:
                    if (TryClickSpot(task, out Vector2 spot)) _cuePath.Add(spot);
                    break;

                case TutorialGesture.Drag:
                    // No end to drag to yet (no turret built): point at the start instead.
                    if (!TryDragRoute(task, _cuePath))
                    {
                        _cuePath.Clear();
                        kind = TutorialGesture.Click;
                        if (TryClickSpot(task, out Vector2 start)) _cuePath.Add(start);
                    }
                    break;

                case TutorialGesture.RightClick:
                    _cuePath.Add(task.Target.HasValue ? CellCentre(task.Target.Value) : BesidePanel(scale));
                    break;
            }

            if (_cuePath.Count == 0) _cue.Hide();
            else _cue.Show(kind, _cuePath, scale, Time.unscaledTime - _cueSince);
        }

        /// <summary>Where a click goes: the first blueprint tile not built yet, else the target, else the first
        /// thing the line boxes that is on screen (a bar key, the wave button).</summary>
        private bool TryClickSpot(TutorialTask task, out Vector2 at)
        {
            for (int i = 0; i < task.Ghost.Length; i++)
            {
                if (_world.TileGrid.Get(task.Ghost[i].Cell) != TileKind.Empty) continue;
                at = CellCentre(task.Ghost[i].Cell);
                return true;
            }

            if (task.Target.HasValue && task.Step != TutorialStep.TurretCoveringTarget)
            {
                at = CellCentre(task.Target.Value);
                return true;
            }

            BuildKind building = LineBuilding(task);
            for (int i = 0; i < task.Focus.Length; i++)
            {
                if (task.Focus[i] == TutorialFocus.Core || task.Focus[i] == TutorialFocus.Gate) continue;
                if (task.Focus[i] == TutorialFocus.Target && task.Step == TutorialStep.TurretCoveringTarget) continue;
                if (!TryScreenRect(task, task.Focus[i], building, out Rect rect)) continue;
                at = rect.center;
                return true;
            }

            at = default;
            return false;
        }

        /// <summary>A drag's route, corner by corner: from the line's target (the ore the run starts on), through
        /// the blueprint's tiles, to one tile past its last along its arrow - the Core, or the turret the belt
        /// feeds. With no blueprint (the player chose where their turret went), straight to the turret built most
        /// recently. Straight runs are one leg, so the dotted path is drawn as the belt will lie.</summary>
        private bool TryDragRoute(TutorialTask task, List<Vector2> route)
        {
            Int2 start;
            if (task.Ghost.Length > 0) start = task.Ghost[0].Cell;
            else if (task.Target.HasValue) start = task.Target.Value;
            else return false;

            var cells = new List<Int2> { start };
            if (task.Ghost.Length > 0)
            {
                for (int i = 0; i < task.Ghost.Length; i++)
                    if (task.Ghost[i].Cell != cells[cells.Count - 1]) cells.Add(task.Ghost[i].Cell);

                TutorialGhost last = task.Ghost[task.Ghost.Length - 1];
                cells.Add(last.Cell + last.Direction.Offset());
            }
            else
            {
                PrepareFeedRoute(task);
                if (_feedRoute.Count < 2) return false;
                cells.Clear();
                cells.AddRange(_feedRoute);
            }

            // Keep only the corners: a cell is dropped when it carries on in the same direction.
            for (int i = 0; i < cells.Count; i++)
            {
                bool corner = i == 0 || i == cells.Count - 1 ||
                    (cells[i].X - cells[i - 1].X) != (cells[i + 1].X - cells[i].X) ||
                    (cells[i].Y - cells[i - 1].Y) != (cells[i + 1].Y - cells[i].Y);
                if (corner) route.Add(CellCentre(cells[i]));
            }

            return route.Count >= 2;
        }

        /// <summary>The common ore target for the route, spotlight and blue tile marker.</summary>
        public Int2? ResolveGuideTarget(TutorialTask task)
        {
            TrackTurrets();
            PrepareFeedRoute(task);
            return _feedRoute.Count > 1 ? _feedRoute[0] : task.Target;
        }

        // Free-placement feed lessons choose an unused ore tile by actual path length.
        // Building the displayed belts does not invalidate the route they are following.
        private void PrepareFeedRoute(TutorialTask task)
        {
            if (task.Gesture != TutorialGesture.Drag || task.Ghost.Length > 0 || !_hasNewestTurret)
            {
                _feedRoute.Clear();
                _hasFeedTask = false;
                return;
            }

            bool keep = _hasFeedTask && _feedTask.Equals(task) && _feedTurret == _newestTurret &&
                        _world.TickCount >= _feedTick && _feedRoute.Count > 1;
            if (keep)
            {
                for (int i = 0; i < _feedRoute.Count - 1; i++)
                {
                    Int2 c = _feedRoute[i];
                    if (_world.TileGrid.Get(c) != TileKind.Belt && !_world.CanPlaceBelt(c))
                    {
                        keep = false;
                        break;
                    }
                }
            }
            _feedTick = _world.TickCount;
            if (keep) return;

            _feedTask = task;
            _hasFeedTask = true;
            _feedTurret = _newestTurret;
            _feedRoute.Clear();
            var candidate = new List<Int2>();
            for (int y = 0; y < _world.Map.Height; y++)
                for (int x = 0; x < _world.Map.Width; x++)
                {
                    var ore = new Int2(x, y);
                    if (!_world.Terrain.HasOre(ore) || !_world.CanPlaceBelt(ore)) continue;
                    candidate.Clear();
                    candidate.Add(ore);
                    if (!TryBeltWay(ore, _newestTurret, candidate)) continue;
                    if (_feedRoute.Count > 0 && candidate.Count >= _feedRoute.Count) continue;
                    _feedRoute.Clear();
                    _feedRoute.AddRange(candidate);
                }

            // If all ore is already belted, a correctly directed existing run can be reused.
            if (_feedRoute.Count == 0 && task.Target.HasValue)
            {
                candidate.Clear();
                candidate.Add(task.Target.Value);
                if (TryBeltWay(task.Target.Value, _newestTurret, candidate))
                    _feedRoute.AddRange(candidate);
            }
        }

        /// <summary>
        /// The shortest run of tiles a belt can be dragged along from <paramref name="from"/> to a tile beside
        /// <paramref name="to"/>, ending on <paramref name="to"/> itself - appended to <paramref name="cells"/>,
        /// which already holds <paramref name="from"/>. Breadth-first over the tiles a belt may be laid on, so it
        /// turns at walls the way the player's drag would have to.
        /// </summary>
        private bool TryBeltWay(Int2 from, Int2 to, List<Int2> cells)
        {
            int width = _world.Map.Width, height = _world.Map.Height;
            var came = new Dictionary<Int2, Int2>();
            var open = new Queue<Int2>();
            came[from] = from;
            open.Enqueue(from);

            Int2 reached = from;
            bool found = false;
            while (open.Count > 0 && !found)
            {
                Int2 c = open.Dequeue();
                for (int d = 0; d < 4; d++)
                {
                    Int2 n = new Int2(c.X + (d == 0 ? 1 : d == 1 ? -1 : 0), c.Y + (d == 2 ? 1 : d == 3 ? -1 : 0));
                    if (n.X < 0 || n.Y < 0 || n.X >= width || n.Y >= height || came.ContainsKey(n)) continue;

                    // Existing belts are usable only along their output direction.
                    if (_world.Belts.TryGet(c, out BeltState belt) && c + belt.Direction.Offset() != n)
                        continue;

                    if (n == to)
                    {
                        reached = c;
                        found = true;
                        break;
                    }

                    if (!_world.CanPlaceBelt(n) && _world.TileGrid.Get(n) != TileKind.Belt) continue;
                    came[n] = c;
                    open.Enqueue(n);
                }
            }

            if (!found) return false;

            var way = new List<Int2>();
            for (Int2 c = reached; c != from; c = came[c]) way.Add(c);
            way.Reverse();
            cells.AddRange(way);
            cells.Add(to);
            return true;
        }

        /// <summary>
        /// A line's words with its key tokens drawn as keycaps (see <see cref="LessonKeys"/>): <c>{key}</c> is the bar
        /// key of the line's building right now, <c>{key:Belt}</c> a named building's, <c>{key:N}</c> any other key.
        /// The bar numbers its keys by position, so a line that wrote the digit down would go wrong the moment the
        /// bar changed.
        /// </summary>
        private string WithHotkey(string text, TutorialTask task)
            => LessonKeys.Expand(text, LineBuilding(task), BarKeyOf, _palette.HudAccent);

        /// <summary>The digit that picks a building on the bar now, or null when the bar does not carry it.</summary>
        private string BarKeyOf(BuildKind building)
        {
            for (int i = 0; i < _world.BarCount; i++)
                if (_world.BarKindAt(i) == building)
                    return BuildInput.HotkeyLabel(i);
            return null;
        }

        /// <summary>Note the turrets standing now and remember the one that appeared last. A turret that is
        /// removed drops out, so a rebuilt one is "the newest" again.</summary>
        private void TrackTurrets()
        {
            TileKind turret = FedTile(BuildKind.Turret);
            if (turret == TileKind.Empty) return;

            _turretsNow.Clear();
            int width = _world.Map.Width, height = _world.Map.Height;
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    var cell = new Int2(x, y);
                    if (_world.TileGrid.Get(cell) != turret) continue;
                    _turretsNow.Add(cell);
                    if (!_turrets.Contains(cell))
                    {
                        _newestTurret = cell;
                        _hasNewestTurret = true;
                    }
                }

            if (_hasNewestTurret && !_turretsNow.Contains(_newestTurret)) _hasNewestTurret = false;

            HashSet<Int2> swap = _turrets;
            _turrets = _turretsNow;
            _turretsNow = swap;
        }

        /// <summary>A tile's centre in screen pixels.</summary>
        private Vector2 CellCentre(Int2 cell)
        {
            if (_camera == null) return default;
            Vector3 p = _camera.WorldToScreenPoint(new Vector3(cell.X + 0.5f, cell.Y + 0.5f, 0f));
            return new Vector2(p.x, p.y);
        }

        /// <summary>Just right of the popup, halfway down it: where a right-click with nothing to point at is
        /// acted out, next to the words it illustrates.</summary>
        private Vector2 BesidePanel(float scale)
        {
            Vector2 corner = _panel.anchoredPosition;   // the popup is placed by its bottom-left corner
            Vector2 size = _panel.sizeDelta;
            return new Vector2(corner.x + size.x + 24f * scale, corner.y + size.y * 0.5f + 12f * scale);
        }

        private static float Height(HudText text, float width)
            => Mathf.Ceil(text.Text.GetPreferredValues(text.Text.text, width, 0f).y) + 2f;

        private static void Place(RectTransform rt, float x, float yFromTop, float width, float height)
        {
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, -yFromTop);
            rt.sizeDelta = new Vector2(width, height);
        }

        // ---------------------------------------------------------------- the boxes

        /// <summary>One box per thing the line is about. World places are measured from the camera every frame,
        /// so a box follows the map as it pans and zooms; HUD pieces are measured by the HUD itself.
        ///
        /// The subjects are merged before anything is drawn: a line that boxes a blueprint and, inside it, the
        /// tile the drag starts on is pointing at one place, and two rectangles around one place cross each
        /// other's edges in the middle of what they are describing. What is drawn, and the hole the dimming
        /// leaves, are both the merged set, so the frame, the hole and the subject are one shape.</summary>
        private void LayoutBoxes(TutorialTask task, float scale, bool done)
        {
            BuildKind building = LineBuilding(task);
            _focusRects.Clear();
            _merges.Clear();

            for (int i = 0; i < task.Focus.Length; i++)
            {
                if (!TryScreenRect(task, task.Focus[i], building, out Rect rect)) continue;
                _merges.Add(OnScreen(Grow(rect, BoxPad * scale)));
            }

            MergeOverlapping(_merges);

            float wave = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * PulseSpeed);
            int used = 0;

            for (int i = 0; i < _merges.Count; i++)
            {
                // One rect for the hole and for the frame: what the frame stands on does not move, so neither the
                // dimming's edge nor the frame's own strokes are re-rasterised while it pulses.
                Rect rect = OnScreen(Grow(_merges[i], BoxClearance * scale));
                _focusRects.Add(rect);

                FocusBox box = BoxAt(used++);
                box.Root.gameObject.SetActive(true);
                box.Root.anchorMin = box.Root.anchorMax = Vector2.zero;
                box.Root.pivot = Vector2.zero;
                box.Root.anchoredPosition = rect.position;
                box.Root.sizeDelta = rect.size;

                // The pulse is the whole of the animation, and it is deep enough to be the cue the breathing used to
                // be: a third of the ink, at the speed of a slow breath. Every piece carries the same alpha, so the
                // corners and the dashes can only ever brighten together.
                // White-4: the sketch's target - red corner brackets over a light-blue wash, no dashes.
                Color colour = done ? HudInk.Good(_palette) : _palette.SpawnMarker;
                float pulse = 0.68f + 0.32f * wave;
                int pieces = PlaceFrame(box, rect.size, Mathf.Max(3f, 3f * scale), scale,
                    WithAlpha(colour, pulse));
                box.HideFrom(pieces);
                box.Wash.Set(WithAlpha(_palette.HudAccent, 0.22f * pulse));
            }

            HideBoxesFrom(used);
        }

        /// <summary>Brackets at the corners and a dashed run between them: an annotation drawn over a picture,
        /// not a panel cut out of it.
        ///
        /// A closed rectangle of solid sides reads as a window the map is seen through, and it is heavy over
        /// the very thing it is meant to show. Brackets hold the four corners - which is where the eye finds a
        /// rectangle - and the dashes carry the edge without closing it, so the boxed tile stays part of the
        /// map. Corners are heavier and longer than the dashes, so the shape reads at any size: on a one-tile box,
        /// where there is no room for a run, the brackets alone still close it.
        ///
        /// The hierarchy is thickness and length, never opacity. At six-tenths of the box's alpha a dash was a pale
        /// peach over the tutorial's cream floor - half a pixel of antialiasing away from invisible - and the pulse
        /// carried it in and out of sight a piece at a time, depending on what each dash happened to be over.
        ///
        /// Every piece is a plain quad sized in pixels - exactly as thick as it says, at any box size and any
        /// stroke, which is the same rule the map's own borders are drawn by and what a nine-sliced ring is
        /// not: one texel of colour stretched by the 9-slice bleeds inward as a gradient and turns the whole
        /// box into a slab of orange.</summary>
        /// <returns>How many pieces it drew, so the rest of the pool can be hidden.</returns>
        private int PlaceFrame(FocusBox box, Vector2 size, float thickness, float scale, Color colour)
        {
            float w = size.x;
            float h = size.y;
            float t = Mathf.Min(thickness, Mathf.Min(w, h) * 0.5f);

            // A bracket never owns more than a corner: two arms have to leave room to breathe between them.
            float arm = Mathf.Min(BracketArm * scale, Mathf.Min(w, h) * 0.45f);

            // The corners are heavier than the dashes between them. Four held corners read as a box even when
            // the edges are only suggested, and it is the corner - not the edge - that says where the box ends.
            float corner = Mathf.Min(t * 1.6f, Mathf.Min(w, h) * 0.3f);

            float dash = Mathf.Max(3f, DashLength * scale);
            float gap = Mathf.Max(2f, DashGap * scale);

            // Eight arms, none overlapping: the horizontal arm owns the corner square and the vertical one
            // starts after it. Two translucent strips crossing would darken the exact pixel the eye lands on.
            int used = 0;
            used = Arm(box, used, new Vector2(0f, 0f), new Vector2(arm, corner), colour);
            used = Arm(box, used, new Vector2(0f, corner), new Vector2(corner, arm - corner), colour);
            used = Arm(box, used, new Vector2(w - arm, 0f), new Vector2(arm, corner), colour);
            used = Arm(box, used, new Vector2(w - corner, corner), new Vector2(corner, arm - corner), colour);
            used = Arm(box, used, new Vector2(0f, h - corner), new Vector2(arm, corner), colour);
            used = Arm(box, used, new Vector2(0f, h - arm), new Vector2(corner, arm - corner), colour);
            used = Arm(box, used, new Vector2(w - arm, h - corner), new Vector2(arm, corner), colour);
            used = Arm(box, used, new Vector2(w - corner, h - arm), new Vector2(corner, arm - corner), colour);

            // The run starts a gap clear of each bracket, so a corner is its own mark and the edge is a rhythm of
            // equal gaps rather than an arm that happens to run into the first dash.
            // White-4: brackets only - the sketch's target has no dashed run between its corners.
            if (BracketsOnly) return used;

            float inset = arm + gap;
            float sideX = w - 2f * inset;
            float sideY = h - 2f * inset;

            used = Dashes(box, used, new Vector2(inset, 0f), Vector2.right, sideX, t, dash, gap, colour);
            used = Dashes(box, used, new Vector2(inset, h - t), Vector2.right, sideX, t, dash, gap, colour);
            used = Dashes(box, used, new Vector2(0f, inset), Vector2.up, sideY, t, dash, gap, colour);
            used = Dashes(box, used, new Vector2(w - t, inset), Vector2.up, sideY, t, dash, gap, colour);

            return used;
        }

        /// <summary>One bracket arm, or nothing where the box is too small to hold it.</summary>
        private int Arm(FocusBox box, int index, Vector2 at, Vector2 size, Color colour)
        {
            if (size.x < 0.5f || size.y < 0.5f) return index;
            Piece(box, index, at, size, colour);
            return index + 1;
        }

        /// <summary>One side's dashes between the two brackets: <paramref name="run"/> pixels from
        /// <paramref name="from"/> along <paramref name="along"/>, <paramref name="cross"/> pixels thick. The
        /// run is divided into as many dashes as fit at this size - capped, so a huge box lengthens its dashes
        /// rather than doubling their count - and a side too short for even one has none at all.</summary>
        private int Dashes(FocusBox box, int index, Vector2 from, Vector2 along, float run, float cross,
            float dash, float gap, Color colour)
        {
            if (run <= gap || cross < 0.5f) return index;

            int count = Mathf.Clamp(Mathf.FloorToInt(run / (dash + gap)), 0, MaxDashes);
            if (count == 0) return index;

            float step = run / count;
            float length = Mathf.Max(2f, step - gap);
            var size = along.x > 0f ? new Vector2(length, cross) : new Vector2(cross, length);

            for (int i = 0; i < count; i++)
                Piece(box, index++, from + along * (i * step), size, colour);

            return index;
        }

        /// <summary>One piece of a box's frame, pooled per box: the index is its slot, so a box whose sides need a
        /// dash more or less reuses the pieces it had and hides the ones it no longer needs.</summary>
        private void Piece(FocusBox box, int index, Vector2 at, Vector2 size, Color colour)
        {
            while (box.Strips.Count <= index)
                box.Strips.Add(HudUi.AdoptBox(ImageNode(box.Root, "strip" + box.Strips.Count), Color.clear));

            HudBox strip = box.Strips[index];
            RectTransform rt = strip.Image.rectTransform;
            strip.Image.gameObject.SetActive(true);
            rt.anchorMin = rt.anchorMax = Vector2.zero;
            rt.pivot = Vector2.zero;
            rt.anchoredPosition = at;
            rt.sizeDelta = size;
            strip.Set(colour);
        }

        /// <summary>Fold every pair of overlapping - or just touching - rectangles into their union, in place,
        /// until nothing overlaps. A handful of boxes, so the quadratic walk costs nothing.</summary>
        private static void MergeOverlapping(List<Rect> rects)
        {
            bool merged = true;
            while (merged)
            {
                merged = false;

                for (int i = 0; i < rects.Count && !merged; i++)
                {
                    for (int j = i + 1; j < rects.Count; j++)
                    {
                        Rect a = Grow(rects[i], 2f);
                        Rect b = rects[j];
                        if (!a.Overlaps(b)) continue;

                        rects[i] = Rect.MinMaxRect(
                            Mathf.Min(rects[i].xMin, b.xMin), Mathf.Min(rects[i].yMin, b.yMin),
                            Mathf.Max(rects[i].xMax, b.xMax), Mathf.Max(rects[i].yMax, b.yMax));
                        rects.RemoveAt(j);
                        merged = true;
                        break;
                    }
                }
            }
        }

        private static Rect Grow(Rect r, float by) => Rect.MinMaxRect(r.xMin - by, r.yMin - by, r.xMax + by, r.yMax + by);

        /// <summary>Kept on screen, so a box around a corner piece of the HUD keeps all four sides.</summary>
        private static Rect OnScreen(Rect r)
        {
            const float edge = 2f;
            return Rect.MinMaxRect(Mathf.Max(edge, r.xMin), Mathf.Max(edge, r.yMin),
                Mathf.Min(Screen.width - edge, r.xMax), Mathf.Min(Screen.height - edge, r.yMax));
        }

        // ---------------------------------------------------------------- where the popup goes

        /// <summary>The popup's bottom-left corner: always the same place, the left column under the status card,
        /// in the room the coached framing leaves left of the map. It never moves between lines, so the player
        /// always knows where to read.</summary>
        private static Vector2 ChoosePanelSpot(float height, float scale)
        {
            float margin = HudLayout.Margin * scale;
            float top = (HudLayout.Margin + HudLayout.StatusHeight + HudLayout.TutorialGap * 2f) * scale;
            return new Vector2(margin, Mathf.Max(margin, Screen.height - top - height));
        }

        /// <summary>The tile a machine the line is about stands as; Empty for a belt or anything that is not a
        /// machine, which the feed box then leaves out.</summary>
        private static TileKind FedTile(BuildKind building)
        {
            if (building == BuildKind.Belt) return TileKind.Empty;
            try { return BuildCatalog.TileFor(building); }
            catch (ArgumentOutOfRangeException) { return TileKind.Empty; }
        }

        // ---------------------------------------------------------------- the dimming

        /// <summary>Darken the screen everywhere but the holes: the screen is cut into a grid along every hole's
        /// edges, and each run of cells in a row that no hole covers becomes one dark strip. A handful of boxes
        /// is a handful of strips. Null or no holes: no dimming at all - a line with nothing boxed is read plain.
        /// The strips take no clicks, so the player can still build anywhere.</summary>
        private void LayoutShade(List<Rect> holes)
        {
            int used = 0;
            if (holes != null && holes.Count > 0)
            {
                var xs = new List<float> { 0f, Screen.width };
                var ys = new List<float> { 0f, Screen.height };
                for (int i = 0; i < holes.Count; i++)
                {
                    xs.Add(holes[i].xMin); xs.Add(holes[i].xMax);
                    ys.Add(holes[i].yMin); ys.Add(holes[i].yMax);
                }
                xs.Sort();
                ys.Sort();

                Color dark = WithAlpha(ShadeColour, ShadeAlpha);
                for (int j = 0; j + 1 < ys.Count; j++)
                {
                    float y0 = ys[j], y1 = ys[j + 1];
                    if (y1 - y0 < 0.5f) continue;

                    float runStart = -1f;
                    for (int i = 0; i + 1 < xs.Count; i++)
                    {
                        float x0 = xs[i], x1 = xs[i + 1];
                        if (x1 - x0 < 0.5f) continue;

                        bool covered = Covered(holes, new Vector2((x0 + x1) * 0.5f, (y0 + y1) * 0.5f));
                        if (!covered && runStart < 0f) runStart = x0;
                        if (covered && runStart >= 0f)
                        {
                            Strip(used++, Rect.MinMaxRect(runStart, y0, x0, y1), dark);
                            runStart = -1f;
                        }
                    }
                    if (runStart >= 0f) Strip(used++, Rect.MinMaxRect(runStart, y0, Screen.width, y1), dark);
                }
            }

            for (int i = used; i < _shades.Count; i++) _shades[i].Image.gameObject.SetActive(false);
        }

        private static bool Covered(List<Rect> holes, Vector2 point)
        {
            for (int i = 0; i < holes.Count; i++)
                if (holes[i].Contains(point)) return true;
            return false;
        }

        private void Strip(int index, Rect rect, Color colour)
        {
            while (_shades.Count <= index)
            {
                RectTransform node = Node(_canvasRoot, "shade" + _shades.Count);
                Image image = node.gameObject.AddComponent<Image>();
                image.raycastTarget = false;   // dims the map, never blocks a click on it
                var shade = new HudBox(image);
                node.SetAsFirstSibling();   // under the boxes and the popup
                _shades.Add(shade);
            }

            HudBox strip = _shades[index];
            RectTransform rt = strip.Image.rectTransform;
            strip.Image.gameObject.SetActive(true);
            rt.anchorMin = rt.anchorMax = Vector2.zero;
            rt.pivot = Vector2.zero;
            rt.anchoredPosition = rect.position;
            rt.sizeDelta = rect.size;
            strip.Set(colour);
        }

        private void HideBoxesFrom(int first)
        {
            for (int i = first; i < _boxes.Count; i++) _boxes[i].Root.gameObject.SetActive(false);
        }

        /// <summary>The building a line is about: the one its rule names, or the first of its blueprint. What a
        /// <see cref="TutorialFocus.BarTile"/> box points at.</summary>
        /// <summary>The bar key a <see cref="TutorialFocus.BarTile"/> box points at: what the player has to pick
        /// up to do the line. A line with a blueprint is done with the blueprint's building (a belt to feed a
        /// turret is picked up as the belt, not the turret); otherwise the building the line's rule names.</summary>
        private static BuildKind BarBuilding(TutorialTask task)
            => NeededTool(task) ?? (task.Ghost != null && task.Ghost.Length > 0 ? task.Ghost[0].Build : LineBuilding(task));

        /// <summary>What the player must have in hand to do this line on the map, or null for a line done with no
        /// building picked up (a popup, a wave call, picking the building itself). A drag lays belt, whatever the
        /// line is about - feeding a turret is done with the belt, not the turret; a placing line uses the building
        /// its blueprint draws, or the one its rule counts.</summary>
        private static BuildKind? NeededTool(TutorialTask task)
        {
            if (task.Gesture == TutorialGesture.Drag) return BuildKind.Belt;

            switch (task.Step)
            {
                case TutorialStep.Acknowledge:
                case TutorialStep.StartWave:
                case TutorialStep.ClearWave:
                case TutorialStep.ClearedWave:
                case TutorialStep.SelectBelt:
                case TutorialStep.SelectTurret:
                case TutorialStep.SelectCutter:
                case TutorialStep.SelectRotator:
                case TutorialStep.SelectBuilding:
                    return null;
            }

            if (task.Gesture != TutorialGesture.Click) return null;
            if (task.Ghost != null && task.Ghost.Length > 0) return task.Ghost[0].Build;
            return TutorialScript.TryRequiredBuilding(task.Step, out BuildKind building) ? building : (BuildKind?)null;
        }

        private static BuildKind LineBuilding(TutorialTask task)
        {
            if (TutorialScript.TryRequiredBuilding(task.Step, out BuildKind building)) return building;
            if (task.Ghost.Length > 0) return task.Ghost[0].Build;

            // A line with no rule building and no blueprint - a research lesson's, a demo's - names its building in
            // Opens.
            return task.Opens.Length > 0 ? task.Opens[0] : BuildKind.Belt;
        }

        /// <summary>The door a line about "the gate" means: the one the wave it is about walks in at, because a
        /// map may have more than one - the first map opens a second one for its last wave - and pointing at the
        /// first would box a gate that wave never uses. Falls back to the map's first door while the clock names
        /// none.</summary>
        private Int2 GateInPlay(MapDefinition map)
        {
            WaveDefinition next = _world != null ? _world.Waves.NextWaveDefinition : null;
            if (next != null)
                for (int g = 0; g < next.Groups.Length; g++)
                {
                    int door = map.ResolveSpawn(next.Groups[g].SpawnPoint);
                    if (door >= 0) return map.SpawnPoints[door];
                }

            return map.SpawnPoints[0];
        }

        private bool TryScreenRect(TutorialTask task, TutorialFocus focus, BuildKind building, out Rect rect)
        {
            rect = default;
            MapDefinition map = _world.Map;

            switch (focus)
            {
                case TutorialFocus.Core:
                    return WorldRect(map.CoreCell.X, map.CoreCell.Y, CoreState.Size, CoreState.Size, out rect);

                case TutorialFocus.Gate:
                    if (map.SpawnPoints.Length == 0) return false;
                    Int2 gate = GateInPlay(map);
                    // White-4: the gate is drawn three tiles wide across the doorway, so the box is too.
                    Vec2 core = _world.Core.Center;
                    float dx = core.X - (gate.X + 0.5f), dy = core.Y - (gate.Y + 0.5f);
                    return Mathf.Abs(dx) >= Mathf.Abs(dy)
                        ? WorldRect(gate.X, gate.Y - 1, 1, 3, out rect)
                        : WorldRect(gate.X - 1, gate.Y, 3, 1, out rect);

                case TutorialFocus.Target:
                    if (_feedRoute.Count > 1 && _hasFeedTask && _feedTask.Equals(task))
                        return WorldRect(FeedRouteBounds(), out rect);
                    if (!task.Target.HasValue) return false;
                    if (task.Step == TutorialStep.TurretCoveringTarget)
                        return WorldRect(ZoneAround(task.Target.Value, 5, 5), out rect);
                    return WorldRect(PatchAround(task.Target.Value), out rect);

                case TutorialFocus.Ghost:
                {
                    if (task.Ghost == null || task.Ghost.Length == 0) return false;
                    int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
                    void Take(Int2 cell)
                    {
                        minX = Math.Min(minX, cell.X);
                        minY = Math.Min(minY, cell.Y);
                        maxX = Math.Max(maxX, cell.X);
                        maxY = Math.Max(maxY, cell.Y);
                    }

                    // The whole job in one box: the blueprint (including two-tile machines), the tile the drag
                    // starts on, and the machine the line is about where it already stands next to the blueprint
                    // (the turret a belt is to feed), so nothing the player has to touch is left in the dark.
                    for (int i = 0; i < task.Ghost.Length; i++)
                    {
                        TutorialGhost g = task.Ghost[i];
                        Take(g.Cell);
                        if (_world.Content.TryMachine(g.Build, out MachineDef mDef) &&
                            MachineFootprint.TrySecond(mDef.Behavior, g.Cell, g.Direction, out Int2 second))
                            Take(second);
                    }
                    if (task.Target.HasValue) Take(task.Target.Value);

                    TileKind fed = FedTile(building);
                    for (int i = 0; i < task.Ghost.Length; i++)
                    {
                        Int2 c = task.Ghost[i].Cell;
                        Int2[] around = { new Int2(c.X + 1, c.Y), new Int2(c.X - 1, c.Y),
                                          new Int2(c.X, c.Y + 1), new Int2(c.X, c.Y - 1) };
                        for (int n = 0; n < around.Length; n++)
                            if (_world.TileGrid.InBounds(around[n]) && _world.TileGrid.Get(around[n]) == fed &&
                                fed != TileKind.Empty)
                                Take(around[n]);
                    }

                    return WorldRect(minX, minY, maxX - minX + 1, maxY - minY + 1, out rect);
                }

                case TutorialFocus.None:
                case TutorialFocus.Demo:
                    return false;

                case TutorialFocus.BarTile:
                    BuildKind? needed = NeededTool(task);
                    if (needed.HasValue && _world.SelectedKind == needed.Value) return false;
                    return _hud != null && _hud.TryFocusRect(focus, BarBuilding(task), out rect);

                default:
                    return _hud != null && _hud.TryFocusRect(focus, building, out rect);
            }
        }

        /// <summary>The union of the starting ore patch and the entire drag route to the target turret, so
        /// the spotlight never leaves the player's newly placed turret in the dark.</summary>
        private RectInt FeedRouteBounds()
        {
            RectInt patch = PatchAround(_feedRoute[0]);
            int minX = patch.xMin, minY = patch.yMin, maxX = patch.xMax - 1, maxY = patch.yMax - 1;
            for (int i = 0; i < _feedRoute.Count; i++)
            {
                Int2 c = _feedRoute[i];
                if (c.X < minX) minX = c.X;
                if (c.Y < minY) minY = c.Y;
                if (c.X > maxX) maxX = c.X;
                if (c.Y > maxY) maxY = c.Y;
            }
            return new RectInt(minX, minY, maxX - minX + 1, maxY - minY + 1);
        }

        /// <summary>A generous local area around a defended road cell, clamped to the map, so free turret
        /// placement keeps the surrounding buildable ground lit.</summary>
        private RectInt ZoneAround(Int2 centre, int radiusX, int radiusY)
        {
            MapDefinition map = _world.Map;
            int minX = Math.Max(0, centre.X - radiusX);
            int minY = Math.Max(0, centre.Y - radiusY);
            int maxX = Math.Min(map.Width - 1, centre.X + radiusX);
            int maxY = Math.Min(map.Height - 1, centre.Y + radiusY);
            return new RectInt(minX, minY, maxX - minX + 1, maxY - minY + 1);
        }

        /// <summary>The tile, or the whole ore patch it is part of: "mine this patch", not "this one square".</summary>
        private RectInt PatchAround(Int2 start)
        {
            MapDefinition map = _world.Map;
            if (!InMap(start) || !_world.Terrain.HasOre(start)) return new RectInt(start.X, start.Y, 1, 1);

            int minX = start.X, minY = start.Y, maxX = start.X, maxY = start.Y;
            var seen = new HashSet<Int2> { start };
            var open = new Queue<Int2>();
            open.Enqueue(start);

            while (open.Count > 0 && seen.Count < 64)
            {
                Int2 c = open.Dequeue();
                minX = Math.Min(minX, c.X);
                minY = Math.Min(minY, c.Y);
                maxX = Math.Max(maxX, c.X);
                maxY = Math.Max(maxY, c.Y);

                foreach (Int2 n in new[] { new Int2(c.X + 1, c.Y), new Int2(c.X - 1, c.Y),
                                          new Int2(c.X, c.Y + 1), new Int2(c.X, c.Y - 1) })
                {
                    if (!InMap(n) || seen.Contains(n) || !_world.Terrain.HasOre(n)) continue;
                    seen.Add(n);
                    open.Enqueue(n);
                }
            }

            return new RectInt(minX, minY, maxX - minX + 1, maxY - minY + 1);

            bool InMap(Int2 c) => c.X >= 0 && c.Y >= 0 && c.X < map.Width && c.Y < map.Height;
        }

        private bool WorldRect(RectInt cells, out Rect rect)
            => WorldRect(cells.x, cells.y, cells.width, cells.height, out rect);

        /// <summary>Tiles to screen pixels: a tile's coordinates are world coordinates, so a cell (x, y) covers
        /// x..x+1 by y..y+1.</summary>
        private bool WorldRect(int x, int y, int width, int height, out Rect rect)
        {
            rect = default;
            if (_camera == null) return false;

            Vector3 a = _camera.WorldToScreenPoint(new Vector3(x, y, 0f));
            Vector3 b = _camera.WorldToScreenPoint(new Vector3(x + width, y + height, 0f));
            rect = Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
            return rect.width > 0f && rect.height > 0f;
        }

        private FocusBox BoxAt(int index)
        {
            while (_boxes.Count <= index)
            {
                RectTransform root = Node(_canvasRoot, "focus" + _boxes.Count);
                RectTransform wash = ImageNode(root, "wash");

                var box = new FocusBox
                {
                    Root = root,
                    Wash = HudUi.AdoptRound(wash, Color.clear, 1.5f),
                };
                root.SetSiblingIndex(_shades.Count);   // over the dimming, under the popup
                _boxes.Add(box);
            }

            return _boxes[index];
        }

        private sealed class FocusBox
        {
            public RectTransform Root;
            public HudBox Wash;

            /// <summary>The frame's pieces - brackets and dashes - pooled in the order they are drawn. One list
            /// rather than four sides: how many pieces a box needs depends on how big it is, and a side that
            /// fits no dashes needs none at all.</summary>
            public readonly List<HudBox> Strips = new List<HudBox>();

            /// <summary>Hide the pieces a smaller frame no longer uses, so the pool can never show a stale
            /// dash from the line before.</summary>
            public void HideFrom(int first)
            {
                for (int i = first; i < Strips.Count; i++) Strips[i].Image.gameObject.SetActive(false);
            }
        }

        // ---------------------------------------------------------------- building

        private void BuildCanvas()
        {
            var canvasGo = new GameObject("CoachCanvas", typeof(Canvas), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);

            Canvas canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 150;   // over the HUD (100), under the menus (200)
            _canvasRoot = (RectTransform)canvasGo.transform;

            _panel = Node(_canvasRoot, "popup");
            // Lifted off the HUD's cards (1.7:1 against the status card above it) and casting the deeper shadow of
            // something that arrived over the game, so the popup separates from the running game behind it.
            // White-4: the sketch's card - black, a hard grey shadow down-right, a red strip along the top.
            RectTransform shadow = ImageNode(_panel, "shadow");
            shadow.offsetMin = new Vector2(3f, -3f);
            shadow.offsetMax = new Vector2(3f, -3f);
            HudUi.AdoptRound(shadow, CardShadow, 10f);
            _panelBack = HudUi.AdoptRound(ImageNode(_panel, "back"), _palette.HudPanel, 10f);
            _panelBack.Image.raycastTarget = true;   // the popup is solid: a click on it is not a click on the map
            _panelFrame = HudUi.AdoptBorder(ImageNode(_panel, "frame"), Color.clear, 10f, 2.5f);
            RectTransform strip = ImageNode(_panel, "strip");
            strip.anchorMin = new Vector2(0f, 1f);
            strip.pivot = new Vector2(0.5f, 1f);
            strip.offsetMin = new Vector2(0f, -5f);
            strip.offsetMax = new Vector2(-10f, 0f);
            HudUi.AdoptBox(strip, _palette.SpawnMarker);

            _counter = Label(_panel, "counter", 11f, FontStyle.Bold, wrap: false, tracked: true);
            // Rich text, so a key a line names is drawn as a keycap (LessonKeys) rather than as a bare letter.
            _title = Label(_panel, "title", TitleSize, FontStyle.Bold, wrap: true, tracked: false, rich: true);
            _body = Label(_panel, "body", BodySize, FontStyle.Normal, wrap: true, tracked: false, rich: true);
            _hint = Label(_panel, "hint", BodySize - 3f, FontStyle.Italic, wrap: true, tracked: false, rich: true);

            // A button is a root with three named pieces under it - the shape HudUi.AdoptButton wires.
            RectTransform buttonRoot = Node(_panel, "next");
            RectTransform buttonShadow = ImageNode(buttonRoot, "next.shadow");
            buttonShadow.offsetMin = new Vector2(4f, -4f);
            buttonShadow.offsetMax = new Vector2(4f, -4f);
            HudUi.AdoptRound(buttonShadow, CardShadow, HudUi.ButtonRadius);
            ImageNode(buttonRoot, "next.back");
            RectTransform label = Node(buttonRoot, "next.label");
            label.gameObject.AddComponent<TextMeshProUGUI>();
            Stretch(label);
            ImageNode(buttonRoot, "next.frame");
            _button = HudUi.AdoptButton(buttonRoot, "NEXT", 15f, _palette.HudPanel, PressButton);

            _icons = new HudIcons(_palette);
            _demo = new MachineDemo(_palette, _icons);
            _demo.Build(_panel);

            _cue.Build(_canvasRoot);

            _panel.gameObject.SetActive(false);
        }

        private void OnDestroy()
        {
            _demo?.Dispose();
            _demo = null;
            _icons?.Dispose();
            _icons = null;
        }

        /// <summary>A full-size child carrying an Image, ready for one of HudUi's Adopt* calls.</summary>
        private static RectTransform ImageNode(Transform parent, string name)
        {
            RectTransform rt = Node(parent, name);
            rt.gameObject.AddComponent<Image>();
            Stretch(rt);
            return rt;
        }

        private HudText Label(RectTransform parent, string name, float size, FontStyle style, bool wrap, bool tracked,
            bool rich = false)
        {
            RectTransform rt = Node(parent, name);
            rt.gameObject.AddComponent<TextMeshProUGUI>();
            return HudUi.AdoptText(rt, size, style, TextAnchor.UpperLeft, wrap, tracked, rich);
        }

        private static RectTransform Node(Transform parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return (RectTransform)go.transform;
        }

        private static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        private static Color WithAlpha(Color c, float a) => new Color(c.r, c.g, c.b, a);
    }
}
