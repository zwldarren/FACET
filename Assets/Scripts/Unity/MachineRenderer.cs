using System.Collections.Generic;
using Facet.Core;
using UnityEngine;

namespace Facet.Game
{
    /// <summary>
    /// Draws every machine as one mesh. A turret's Aim and Armed state, an operator's held piece, a pipe's
    /// item in transit and a splitter's ports all change while the player watches, so this view rebuilds
    /// every frame; outline widths therefore stay a true 2 px at any zoom.
    ///
    /// A building's <em>body</em> may be overridden from the Palette's <see cref="Palette.Visuals"/> - a
    /// Sprite replacing the flat body, or a procedural override picking a different silhouette/colour.
    /// Functional overlays are never overridden (a turret keeps its barrel and round, an operator and a
    /// splitter their port stubs and chamber badge), so a re-skinned building still reads its state.
    ///
    /// Drawing dispatches on the machine's <see cref="BehaviorKind"/>, not its tile kind, and asks for the
    /// override of the <em>build kind</em> it was handed - which is what lets a second gun or a second
    /// operator exist without a line here.
    ///
    /// Each behaviour's readout:
    /// operator (cutter, rotator, stacker) - the chambered body, a stub per wired port and the piece in the
    /// chamber as its badge; pipe - the tube across the jumped tile and the item riding it; splitter - the
    /// hub with a stub per live port read off the belts; sorter - a triangle whose apex points out the exit
    /// side, with its badge at the centre; turret - the barrel and the round in its chamber, so an empty
    /// badge is the "starved" state; wall - a plain block whose damage tint is its state; sink - the same
    /// block with a pit in it and a lane in from every side, which is the one building whose arrows all
    /// point <em>in</em>.
    /// </summary>
    [DefaultExecutionOrder(105)]
    public sealed class MachineRenderer : MeshView
    {
        private readonly FeedbackEvents _feedback = new FeedbackEvents();
        private float _seconds;

        private static readonly Dir[] Sides = { Dir.North, Dir.East, Dir.South, Dir.West };

        private readonly List<MachineSnapshot> _machines = new List<MachineSnapshot>();
        private readonly Dictionary<VisualStyle, Vector2[]> _overridePoints = new Dictionary<VisualStyle, Vector2[]>();

        /// <summary>Scratch barrel points, reused so a per-machine-per-frame array is not allocated.</summary>
        private readonly Vector2[] _barrel = new Vector2[4];

        /// <summary>The shipped silhouettes, cached; a procedural override supplies its own points.</summary>
        private Vector2[] _operatorBody;
        private Vector2[] _turretBody;
        private Vector2[] _turretHead;
        private Vector2[] _splitterHub;

        /// <summary>The wall's inset block, cached like the other silhouettes.</summary>
        private Vector2[] _wallBody;

        /// <summary>The sink's block and the pit in its middle, cached like the other silhouettes.</summary>
        private Vector2[] _sinkBody;
        private Vector2[] _sinkHole;

        /// <summary>The cutter's body, one per facing: the fork lies along its flow, so the four facings
        /// are four shapes rather than one rotated - which is what lets every body be rounded once, at
        /// start-up, instead of per machine per frame.</summary>
        private Vector2[][] _cutterBodies;

        private ShapeIconSet _carriedIcons;
        private ShapeIconSet _roundIcons;
        private ShapeIconSet _pipeIcons;

        protected override Palette.Layer Layer => Colors.MachineLayer;

        /// <summary>Machines are things standing on the ground, so each one drops a shadow behind it.</summary>
        protected override bool CastsShadows => true;

        /// <summary>The player's authored look for one building, or null when none is authored - the
        /// normal case, since the override block is purely additive. Callers read through
        /// <see cref="BodyOf"/> / <see cref="FillOf"/> / <see cref="OutlineOf"/> or guard the reference.</summary>
        private VisualStyle Over(BuildKind kind) => Colors.Visuals.Machines.For(kind);

        /// <summary>The points to draw a body with: the authored shape when the override ticks one,
        /// otherwise the shipped silhouette.</summary>
        private Vector2[] BodyOf(VisualStyle style, Vector2[] shipped)
            => Overridden(style) && _overridePoints.TryGetValue(style, out Vector2[] points) ? points : shipped;

        /// <summary>A body's fill: the authored colour when overridden, otherwise what the machine's
        /// behaviour calls for.</summary>
        private Color FillOf(VisualStyle style, BehaviorKind behavior)
            => Overridden(style) ? style.Fill : Colors.BodyColor(behavior);

        /// <summary>A body's fill after damage: reddened toward <see cref="CoreView"/>'s hurt colour as
        /// health drains. An indestructible building (MaxHp 0) is never tinted; sprite bodies pass
        /// through too, with white as the healthy end.</summary>
        private Color Damaged(Color body, in MachineSnapshot machine)
            => machine.MaxHp <= 0f ? body : Color.Lerp(Colors.CoreDamage, body, machine.HealthFraction);

        private Color OutlineOf(VisualStyle style)
            => Overridden(style) ? style.Outline : Colors.Outline;

        /// <summary>The outline width a body draws with: the authored width when the style overrides
        /// the body procedurally, otherwise the run's default.</summary>
        private float BodyOutlineWidth(VisualStyle style, float outlineWidth)
            => Overridden(style) ? OutlineWidthFor(style) : outlineWidth;

        /// <summary>Whether the palette authored a replacement for this content's body.</summary>
        private static bool Overridden(VisualStyle style) => style != null && style.Override;

        /// <summary>Whether the replacement is a sprite rather than a procedural silhouette; a sprite
        /// replaces the body only, keeping the functional overlays.</summary>
        private static bool IsSprite(VisualStyle style)
            => Overridden(style) && style.Source == VisualSource.Sprite;

        protected override void OnInitialized()
        {
            _feedback.Reset(World.Events);
            // A placed body's animation must not regenerate override polygons on each frame.
            foreach (BuildKind kind in World.Content.BuildKinds)
            {
                VisualStyle style = Over(kind);
                if (Overridden(style) && !IsSprite(style) && !_overridePoints.ContainsKey(style))
                    _overridePoints.Add(style, VisualShapes.Points(style, Colors.CircleSides));
            }
            Palette.MachineLook look = Colors.Machines;

            // Every body is the same silhouette with its points taken off: one corner radius across the
            // whole family is what makes a board of them read as cast parts rather than cut paper.
            float corner = look.CornerRadius;

            // First vertex at 30 degrees puts a flat edge up, matching the ground ore marks; a
            // procedural override supplies its own. The three operators share this chambered body - what
            // tells a cutter from a rotator on screen is its badge and its role colour, exactly as a
            // second gun is the first one's octagon in a darker body colour.
            _operatorBody = ProcMesh.Rounded(ProcMesh.RegularPolygon(6, look.OperatorRadius, 30f), corner);
            _turretBody = ProcMesh.Rounded(ProcMesh.RegularPolygon(8, look.TurretRadius), corner);
            _turretHead = ProcMesh.RegularPolygon(Mathf.Max(8, Colors.CircleSides), look.TurretRadius * 0.6f);
            _splitterHub = ProcMesh.Rounded(
                ProcMesh.RegularPolygon(4, look.SplitterHubHalfSize * 1.4143f, 45f), corner);

            // The wall's block: a square inset from the cell edge, so neighbours still show the grid line.
            _wallBody = ProcMesh.Rounded(
                ProcMesh.RegularPolygon(4, (0.5f - look.WallInset) * 1.4143f, 45f), corner);

            // The sink: the same kind of block with a pit cut in it. Both are a square, because both are a
            // building with no machinery on top - what tells them apart is the hole, not the outline.
            _sinkBody = ProcMesh.Rounded(
                ProcMesh.RegularPolygon(4, (0.5f - look.SinkInset) * 1.4143f, 45f), corner);
            _sinkHole = ProcMesh.Rounded(
                ProcMesh.RegularPolygon(4, look.SinkHoleHalfSize * 1.4143f, 45f), corner * 0.6f);

            // The cutter's fork lies along its flow, so its four facings are four shapes rather than one
            // turned: cached here, which is what lets a per-frame view append a rounded body that was
            // built once.
            _cutterBodies = new Vector2[4][];
            for (int facing = 0; facing < _cutterBodies.Length; facing++)
                _cutterBodies[facing] = ProcMesh.Rounded(
                    CutterBodyFigure((Dir)facing, look.OperatorRadius), corner);

            // The badges follow the item overrides, so a re-skinned mineral reads the same everywhere.
            // (Decomposer* are the chamber's two radii; the field names keep their old spelling because
            // renaming a serialized field would silently drop its value out of Assets/Data/Palette.asset.)
            _carriedIcons = Colors.ShapeIcons(look.OperatorIconRadius, Colors.OutlinePixels);
            _roundIcons = Colors.ShapeIcons(Colors.DemandFigureRadius, Colors.OutlinePixels);
            _pipeIcons = Colors.ShapeIcons(look.PipeItemRadius, Colors.OutlinePixels);
        }

        /// <summary>Everything this view draws moves or changes state every tick, so it rebuilds
        /// every frame.</summary>
        protected override void OnWorldRebound() => _feedback.Reset(World.Events);

        protected override void Observe(in ViewFrame frame)
        {
            _seconds = frame.Seconds;
            _feedback.Capture(World.Events, _seconds,
                (1 << (int)SimEventKind.Built) | (1 << (int)SimEventKind.Removed) |
                (1 << (int)SimEventKind.BuildingDestroyed) | (1 << (int)SimEventKind.ShotFired),
                Colors.Feedback.Active);
            MarkDirty();
        }

        protected override void AppendFrame(in ViewFrame frame)
        {
            World.Machines.GetMachines(_machines);
            float outlineWidth = OutlineWidth;
            BeginSprites();

            for (int i = 0; i < _machines.Count; i++)
            {
                GeometryMark mark = MarkGeometry();
                switch (_machines[i].Behavior)
                {
                    case BehaviorKind.Cutter: AppendCutter(_machines[i], outlineWidth); break;
                    case BehaviorKind.Rotator:
                    case BehaviorKind.Stacker: AppendOperator(_machines[i], outlineWidth); break;
                    case BehaviorKind.Pipe: AppendPipe(_machines[i], outlineWidth); break;
                    case BehaviorKind.Splitter: AppendSplitter(_machines[i], outlineWidth); break;
                    case BehaviorKind.Turret: AppendTurret(_machines[i], outlineWidth); break;
                    case BehaviorKind.Sink: AppendSink(_machines[i], outlineWidth); break;
                    case BehaviorKind.None: AppendWall(_machines[i], outlineWidth); break;
                    default:
                        // An undrawn behaviour would be invisible on screen; say so instead. (MachineSystem's
                        // start-up check normally catches this first; this is the view's half of the rule.)
                        throw new System.ArgumentOutOfRangeException(
                            nameof(_machines), _machines[i].Behavior,
                            "a new behaviour must get a drawing case in MachineRenderer");
                }
                MachineSnapshot machine = _machines[i];
                float scale = PlacementScale(machine.Cell);
                if (!Mathf.Approximately(scale, 1f))
                {
                    Vector2 pivot = CellCentre(machine.Cell);
                    if (MachineFootprint.TrySecond(machine.Behavior, machine.Cell, machine.Direction, out Int2 second))
                        pivot = (pivot + CellCentre(second)) * 0.5f;
                    ScaleGeometry(mark, pivot, scale);
                }
                AppendMuzzle(machine);
            }

            EndSprites();
        }

        private float PlacementScale(Int2 cell)
        {
            // A removal after a build cancels the old pop, even if a new occupant shares the tile.
            for (int i = 0; i < _feedback.Count; i++)
            {
                FeedbackEvents.Entry entry = _feedback[i];
                if (entry.Event.Cell != cell) continue;
                if (entry.Event.Kind == SimEventKind.Removed || entry.Event.Kind == SimEventKind.BuildingDestroyed) return 1f;
                if (entry.Event.Kind != SimEventKind.Built) continue;
                float t = (_seconds - entry.Seconds) / Mathf.Max(0.01f, Colors.Feedback.PlacementSeconds);
                return t >= 0f && t < 1f ? Mathf.LerpUnclamped(0.7f, 1f, ViewFeedback.EaseOutBack(t)) : 1f;
            }
            return 1f;
        }

        private void AppendMuzzle(in MachineSnapshot machine)
        {
            if (machine.Behavior != BehaviorKind.Turret ||
                !_feedback.Latest(SimEventKind.ShotFired, machine.Cell, out FeedbackEvents.Entry shot)) return;
            float t = (_seconds - shot.Seconds) / Mathf.Max(0.01f, Colors.Feedback.MuzzleSeconds);
            if (t < 0f || t >= 1f) return;
            Vector2 direction = new Vector2(machine.Aim.X, machine.Aim.Y).normalized;
            if (direction.sqrMagnitude < 0.001f)
            {
                Vec2 facing = machine.Direction.ToVec();
                direction = new Vector2(facing.X, facing.Y);
            }
            Vector2 tip = CellCentre(machine.Cell) + direction * Colors.Machines.BarrelLength;
            Color flash = Colors.Feedback.FullHit;
            flash.a *= 1f - t;
            AppendFeedbackRing(tip, 0.06f + 0.12f * t, Colors.Feedback.StrokePixels, flash, 12);
            AppendLane(tip, tip + direction * (0.22f * (1f - t)),
                WorldPerPixel * Colors.Feedback.StrokePixels, flash);
        }

        /// <summary>Hexagon body with the piece in the chamber as its badge (nothing when the chamber is
        /// empty), plus a stub on every wired side; no facing chevron, since the outlets are read off the
        /// belts as the tick does.
        ///
        /// The rotator and the stacker share this path because they are one archetype: a machine on one tile
        /// with a chamber and the belts around it. The cutter is the third operator and does not - it stands
        /// on two tiles and draws the fork, see <see cref="AppendCutter"/>. The badge is the snapshot's, read
        /// by <see cref="MachineField"/> through <see cref="MachineReading.Badge"/>, so a new operator needs
        /// no line here.</summary>
        private void AppendOperator(in MachineSnapshot machine, float outlineWidth)
        {
            var centre = CellCentre(machine.Cell);
            VisualStyle style = Over(machine.Build);

            // 0.8 r is inside the hexagon's flat edge (apothem 0.866 r), so the body covers each stub's inner end.
            AppendPortStubs(machine, centre, Colors.Machines.OperatorRadius * 0.8f);

            if (IsSprite(style))
            {
                AppendShadow(_operatorBody, centre + style.Offset);
                DrawSprite(style, centre, Damaged(Color.white, machine));
            }
            else
            {
                AppendBody(BodyOf(style, _operatorBody), centre,
                    Damaged(FillOf(style, machine.Behavior), machine),
                    OutlineOf(style), BodyOutlineWidth(style, outlineWidth));
            }

            AppendIcon(_carriedIcons, machine.Shape, centre, null);
        }

        /// <summary>
        /// The cutter: the one machine drawn over two tiles, because the second tile is the whole point of it.
        /// One body across the pair, the blade down the lane the belt feeds, a docking stub in each of the two
        /// lanes it forks into, and each lane's pending piece worn as its own badge - so a cutter with a
        /// blocked outlet shows <em>which</em> half is waiting where.
        ///
        /// The blade lies <em>along</em> the flow, in the lane the belt runs in, rather than across the cell: the
        /// item is cut on its own centre line as it arrives, one half carries on down that lane and the other
        /// leaves a lane over. That is why the second tile is there, and why the drawn knife sits in the lane
        /// rather than between them.
        /// </summary>
        private void AppendCutter(in MachineSnapshot machine, float outlineWidth)
        {
            Palette.MachineLook look = Colors.Machines;
            VisualStyle style = Over(machine.Build);

            Dir flow = machine.Direction;
            Dir lane = MachineFootprint.LaneOf(flow);
            Int2 laneCell = machine.Cell + lane.Offset();

            Vec2 flow2 = flow.ToVec();
            var forward = new Vector2(flow2.X, flow2.Y);
            var centre = CellCentre(machine.Cell);
            var laneCentre = CellCentre(laneCell);
            Color body = Damaged(FillOf(style, machine.Behavior), machine);

            // Each tile's own ports: the snapshot's mask is the machine's, which is what the card wants, but a
            // stub belongs on the tile whose side the belt docks with - and the two lanes are two tiles.
            World.Machines.PortMasksAt(machine.Cell, out DirMask inHere, out DirMask outHere);
            World.Machines.PortMasksAt(laneCell, out DirMask inThere, out DirMask outThere);
            AppendPortStubs(inHere, outHere, centre, look.OperatorRadius * 0.8f);
            AppendPortStubs(inThere, outThere, laneCentre, look.OperatorRadius * 0.8f);

            if (IsSprite(style))
            {
                // An authored body replaces the machine's mark; where it stands is still the pair of tiles the
                // blade and the badges are drawn against, and the fork is still what it stands on.
                AppendShadow(CutterBodyFor(flow), centre + style.Offset);
                DrawSprite(style, centre, Damaged(Color.white, machine));
            }
            else
            {
                // An authored procedural body is one silhouette, so it stands on the tile the player placed and
                // the second lane keeps its blade, stub and badge; the shipped look is the fork itself.
                Vector2[] points = Overridden(style)
                    ? BodyOf(style, _operatorBody)
                    : CutterBodyFor(flow);

                AppendBody(points, centre, body, OutlineOf(style), BodyOutlineWidth(style, outlineWidth));
            }

            // Subtle dual-lane channel beds inside the housing so the two parallel lanes read immediately.
            Color channel = Color.Lerp(body, Colors.Outline, 0.28f);
            float channelHalf = look.OperatorRadius * 0.56f;
            float channelSpan = look.OperatorRadius * 0.72f;
            AppendLane(centre - forward * channelSpan, centre + forward * channelSpan, channelHalf, channel);
            AppendLane(laneCentre - forward * channelSpan, laneCentre + forward * channelSpan, channelHalf, channel);

            // Dividing seam between the two bays, plus a short cross-transfer slot showing where the
            // displaced half shifts over into the second lane.
            Vector2 midBetween = (centre + laneCentre) * 0.5f;
            AppendLane(midBetween - forward * (look.OperatorRadius * 0.65f),
                midBetween + forward * (look.OperatorRadius * 0.65f), outlineWidth * 0.45f, Colors.Outline);
            AppendLane(centre, laneCentre, outlineWidth * 0.55f, channel);

            // The blade: a high-contrast steel cutting rail down the primary lane's centre line, backed
            // by outline ink so it pops clearly against the dark housing.
            float bladeSpan = look.OperatorRadius * 0.58f;
            AppendLane(centre - forward * bladeSpan, centre + forward * bladeSpan,
                outlineWidth * 1.15f, Colors.Outline);
            AppendLane(centre - forward * (bladeSpan * 0.92f), centre + forward * (bladeSpan * 0.92f),
                outlineWidth * 0.55f, Colors.MachineIdle);

            // Permanent port direction indicators so input (back) and both outputs (front) are unmistakable
            // even before belts are connected.
            Dir back = flow.Opposite();
            bool hasInput = inHere.Has(back) || inThere.Has(back);
            // White-4: glyphs are the accent blue now, so a missing input says so in red.
            Color inColor = hasInput ? Colors.MachineIdle : Colors.SpawnMarker;
            AppendChevron(centre - forward * 0.34f, flow,
                look.ChevronBack * 0.85f, look.ChevronHalfWidth * 1.05f, look.ChevronLength * 1.05f, inColor);

            float warnPulse = 0.55f + 0.45f * Mathf.Abs(Mathf.Sin(_seconds * 5f));
            Color missingOut = Color.Lerp(Colors.MachineIdle, Colors.BeltBlocked, warnPulse);
            bool primaryMissing = !machine.Shape.IsEmpty && !outHere.Has(flow);
            bool laneMissing = !machine.Shape2.IsEmpty && !outThere.Has(flow);

            AppendChevron(centre + forward * 0.34f, flow,
                look.ChevronBack * 0.85f, look.ChevronHalfWidth * 1.05f, look.ChevronLength * 1.05f,
                primaryMissing ? missingOut : Colors.MachineIdle);
            AppendChevron(laneCentre + forward * 0.34f, flow,
                look.ChevronBack * 0.85f, look.ChevronHalfWidth * 1.05f, look.ChevronLength * 1.05f,
                laneMissing ? missingOut : Colors.MachineIdle);

            AppendIcon(_carriedIcons, machine.Shape, centre, null);
            AppendIcon(_carriedIcons, machine.Shape2, laneCentre, null);
        }

        /// <summary>
        /// The cutter's body, in the tile's own frame with the machine's cell at the origin: one box spanning
        /// the two tiles it stands on, as wide across the flow as every other operator's body and twice as long
        /// along the lane, so the silhouette itself says "this machine is two tiles wide".
        /// </summary>
        public static Vector2[] CutterBodyFigure(Dir facing, float half)
        {
            Vec2 facing2 = facing.ToVec();
            var forward = new Vector2(facing2.X, facing2.Y);

            // The lane lies to the machine's right, which is the flow turned a quarter clockwise - the same
            // handedness MachineFootprint states, read here in a right-handed frame so the winding stays CCW.
            var right = new Vector2(-forward.y, forward.x);

            Vector2 Corner(float along, float across) => forward * along + right * across;

            return new[]
            {
                Corner(-half, -1f - half),
                Corner(half, -1f - half),
                Corner(half, half),
                Corner(-half, half),
            };
        }

        /// <summary>A 3-tile bridge: an entry bed on the home tile, elevated twin rails with collars
        /// spanning over the unowned middle tile, and an exit bed on the far tile two cells ahead. Whatever
        /// sits on the middle tile shows cleanly under the bridge. The carried item rides from the entry
        /// edge across all 3 tiles to the exit edge at its work fraction.</summary>
        private void AppendPipe(in MachineSnapshot machine, float outlineWidth)
        {
            var centre = CellCentre(machine.Cell);
            Vec2 forward2 = machine.Direction.ToVec();
            var forward = new Vector2(forward2.X, forward2.Y);
            var right = new Vector2(-forward.y, forward.x);
            VisualStyle style = Over(machine.Build);
            Color body = Damaged(FillOf(style, machine.Behavior), machine);

            Palette.MachineLook look = Colors.Machines;
            Vector2 entry = centre - forward * 0.5f;
            Vector2 rise = centre + forward * 0.5f;
            Vector2 drop = centre + forward * 1.5f;
            Vector2 exit = centre + forward * 2.5f;
            Vector2 exitCentre = centre + forward * 2f;

            if (IsSprite(style))
            {
                AppendShadowLane(entry + right * look.PipeRailOffset, exit + right * look.PipeRailOffset,
                    look.PipeRailWidth);
                AppendShadowLane(entry - right * look.PipeRailOffset, exit - right * look.PipeRailOffset,
                    look.PipeRailWidth);
                DrawSprite(style, centre, Damaged(Color.white, machine));
                DrawSprite(style, exitCentre, Damaged(Color.white, machine));
                AppendChevron(machine.Cell, machine.Direction, body);
            }
            else
            {
                // Entry bed (tile 0) and exit bed (tile 2) sit on the ground in the belts' colours.
                Palette.BeltLook bed = Colors.Belts;
                float rail = Mathf.Max(0f, bed.RailWidth);
                if (rail > 0f)
                {
                    AppendLane(entry, rise, bed.HalfWidth + rail, Colors.BeltRail);
                    AppendLane(drop, exit, bed.HalfWidth + rail, Colors.BeltRail);
                }
                AppendLane(entry, rise, bed.HalfWidth, Colors.Belt);
                AppendLane(drop, exit, bed.HalfWidth, Colors.Belt);

                // Elevated twin rails spanning cleanly over the jumped middle tile (tile 1).
                AppendLane(rise + right * look.PipeRailOffset, drop + right * look.PipeRailOffset,
                    look.PipeRailWidth, body);
                AppendLane(rise - right * look.PipeRailOffset, drop - right * look.PipeRailOffset,
                    look.PipeRailWidth, body);

                // Shadow under the elevated rails only, so the bridge reads as raised above the middle tile.
                AppendShadowLane(rise + right * look.PipeRailOffset, drop + right * look.PipeRailOffset,
                    look.PipeRailWidth);
                AppendShadowLane(rise - right * look.PipeRailOffset, drop - right * look.PipeRailOffset,
                    look.PipeRailWidth);

                // One collar on each edge of the jumped middle tile, anchoring both ends of the bridge.
                float ct = look.PipeCollarThickness;
                float cw = look.PipeCollarHalfWidth;
                AppendLane(rise + right * cw, rise - right * cw, ct, body);
                AppendLane(drop + right * cw, drop - right * cw, ct, body);

                // Entry chevron on tile 0 and exit chevron on tile 2 so flow direction (in -> out) is unmistakable.
                AppendChevron(centre, machine.Direction, look.ChevronBack, look.ChevronHalfWidth,
                    look.ChevronLength, Colors.HudAccent);
                AppendChevron(exitCentre, machine.Direction, look.ChevronBack, look.ChevronHalfWidth,
                    look.ChevronLength, body);
            }

            AppendIcon(_pipeIcons, machine.Shape, entry + forward * (3f * machine.Work), null);
        }

        /// <summary>Classic 1x2 across-the-flow balancer: one housing spanning both parallel lanes, recessed
        /// lane channels linked by a central balance bridge + diamond hub, two back IN chevrons, and two
        /// front OUT chevrons.</summary>
        private void AppendSplitter(in MachineSnapshot machine, float outlineWidth)
        {
            Palette.MachineLook look = Colors.Machines;
            VisualStyle style = Over(machine.Build);

            Dir flow = machine.Direction;
            Dir lane = MachineFootprint.LaneOf(flow);
            Int2 laneCell = machine.Cell + lane.Offset();

            Vec2 flow2 = flow.ToVec();
            var forward = new Vector2(flow2.X, flow2.Y);
            var centre = CellCentre(machine.Cell);
            var laneCentre = CellCentre(laneCell);
            Vector2 midBetween = (centre + laneCentre) * 0.5f;
            Color body = Damaged(FillOf(style, machine.Behavior), machine);

            World.Machines.PortMasksAt(machine.Cell, out DirMask inHere, out DirMask outHere);
            World.Machines.PortMasksAt(laneCell, out DirMask inThere, out DirMask outThere);
            AppendPortStubs(inHere, outHere, centre, look.OperatorRadius * 0.8f);
            AppendPortStubs(inThere, outThere, laneCentre, look.OperatorRadius * 0.8f);

            if (IsSprite(style))
            {
                AppendShadow(CutterBodyFor(flow), centre + style.Offset);
                DrawSprite(style, centre, Damaged(Color.white, machine));
            }
            else
            {
                Vector2[] points = Overridden(style)
                    ? BodyOf(style, _splitterHub)
                    : CutterBodyFor(flow);

                AppendBody(points, centre, body, OutlineOf(style), BodyOutlineWidth(style, outlineWidth));
            }

            // Dual parallel lane channels linked across the middle by a balance bridge.
            Color channel = Color.Lerp(body, Colors.Outline, 0.28f);
            float channelHalf = look.OperatorRadius * 0.52f;
            float channelSpan = look.OperatorRadius * 0.72f;
            AppendLane(centre - forward * channelSpan, centre + forward * channelSpan, channelHalf, channel);
            AppendLane(laneCentre - forward * channelSpan, laneCentre + forward * channelSpan, channelHalf, channel);
            AppendLane(centre, laneCentre, look.OperatorRadius * 0.42f, channel);

            // Central cross-balance bar + bright diamond hub distinguishing Splitter from Cutter.
            AppendLane(centre, laneCentre, outlineWidth * 0.95f, Colors.Outline);
            AppendLane(centre, laneCentre, outlineWidth * 0.48f, Colors.MachineIdle);
            AppendBody(ProcMesh.RegularPolygon(4, 0.16f, 0f), midBetween, Colors.MachineIdle, Colors.Outline,
                outlineWidth * 0.6f, slab: false);

            // 2 back IN chevrons (HudAccent) and 2 front OUT chevrons (MachineIdle).
            AppendChevron(centre - forward * 0.34f, flow,
                look.ChevronBack * 0.82f, look.ChevronHalfWidth * 1.0f, look.ChevronLength * 1.0f, Colors.HudAccent);
            AppendChevron(laneCentre - forward * 0.34f, flow,
                look.ChevronBack * 0.82f, look.ChevronHalfWidth * 1.0f, look.ChevronLength * 1.0f, Colors.HudAccent);
            AppendChevron(centre + forward * 0.34f, flow,
                look.ChevronBack * 0.82f, look.ChevronHalfWidth * 1.0f, look.ChevronLength * 1.0f, Colors.MachineIdle);
            AppendChevron(laneCentre + forward * 0.34f, flow,
                look.ChevronBack * 0.82f, look.ChevronHalfWidth * 1.0f, look.ChevronLength * 1.0f, Colors.MachineIdle);

            AppendIcon(_carriedIcons, machine.Shape, midBetween, null);
        }

        /// <summary>A cached polygon rotated about the origin by an angle in degrees, through a scratch
        /// array, so a per-frame view allocates nothing to turn a shape. Rotation preserves the
        /// counter-clockwise winding <see cref="ProcMesh.AppendPolygon"/>'s outline normals depend on.</summary>
        private void AppendRotatedPolygon(Vector2[] points, Vector2[] scratch, Vector2 centre,
            float angleDegrees, Color fill, Color outline, float width)
        {
            AppendBody(Rotated(points, scratch, angleDegrees), centre, fill, outline, width);
        }

        /// <summary>The same turn, for a caller that wants the turned points rather than a drawn body - a
        /// sprite-overridden sorter still stands on the shipped triangle, so its shadow is that figure
        /// turned. Trig is computed once per body, never once per vertex; the returned array is the caller's
        /// scratch and lives only until the next turn.</summary>
        private static Vector2[] Rotated(Vector2[] points, Vector2[] scratch, float angleDegrees)
        {
            float radians = angleDegrees * Mathf.Deg2Rad;
            float cos = Mathf.Cos(radians);
            float sin = Mathf.Sin(radians);

            for (int i = 0; i < points.Length; i++)
            {
                Vector2 p = points[i];
                scratch[i] = new Vector2(p.x * cos - p.y * sin, p.x * sin + p.y * cos);
            }

            return scratch;
        }

        /// <summary>The cutter's shipped fork for one facing. The cache holds one body per cardinal, and a
        /// direction it does not hold - a diagonal, if <see cref="Dir"/> ever grows one - falls back to the
        /// operator body rather than throwing inside the per-frame draw.</summary>
        private Vector2[] CutterBodyFor(Dir flow)
        {
            int index = (int)flow;
            Debug.Assert(index >= 0 && index < _cutterBodies.Length, "a cutter facing is not a cardinal");
            return index >= 0 && index < _cutterBodies.Length ? _cutterBodies[index] : _operatorBody;
        }

        /// <summary>One machine body: the shadow it drops, then its fill and outline. Every body in this
        /// view comes through here, so no machine can end up the only one standing on nothing.</summary>
        private void AppendBody(IReadOnlyList<Vector2> points, Vector2 centre, Color fill, Color outline,
            float width, bool slab = true)
        {
            if (!slab)
            {
                AppendShadow(points, centre);
                AppendPolygon(points, centre, fill, outline, width);
                return;
            }

            // White-4: every building stands on a light-grey slab a little larger than its dark face, the slab
            // carrying the outline and the shadow; the face sits on it with no outline of its own.
            Vector2[] grown = Grown(points, SlabGrowth);
            AppendShadow(grown, centre);
            AppendPolygon(grown, centre, Slab, outline, width);
            AppendPolygon(points, centre, fill, fill, 0f);
        }

        private const float SlabGrowth = 1.18f;
        private static readonly Color Slab = new Color(0.914f, 0.922f, 0.937f, 1f);
        private Vector2[] _grown = new Vector2[0];

        /// <summary>The same polygon scaled about its own origin; reuses one scratch array.</summary>
        private Vector2[] Grown(IReadOnlyList<Vector2> points, float factor)
        {
            if (_grown.Length != points.Count) _grown = new Vector2[points.Count];
            for (int i = 0; i < points.Count; i++) _grown[i] = points[i] * factor;
            return _grown;
        }

        /// <summary>The rotation scratch, grown to fit whatever body it is handed - an override's
        /// silhouette may have more corners than the shipped triangle.</summary>
        private static Vector2[] ScratchFor(ref Vector2[] scratch, int length)
        {
            if (scratch == null || scratch.Length < length) scratch = new Vector2[length];
            return scratch;
        }

        /// <summary>The angle a machine faces, in degrees, with an east-facing default's vertex at
        /// zero - which is the convention <see cref="ProcMesh.RegularPolygon"/> builds point lists in.</summary>
        private static float FacingAngle(Dir direction)
        {
            Vec2 facing = direction.ToVec();
            return Mathf.Atan2(facing.Y, facing.X) * Mathf.Rad2Deg;
        }

        /// <summary>One stub per live port on a cell, drawn straight from the machine's computed
        /// <see cref="MachineSnapshot.InMask"/> / <see cref="MachineSnapshot.OutMask"/>: an input side
        /// gets a stub with an inward chevron, an output side one with an outward chevron, a side with
        /// no belt (or a belt running past) gets nothing. Shared by the splitter, the operators and
        /// the sorter - the machines whose ports *are* the belts around them - and read from the same
        /// mask the tick pushes through, so the picture cannot drift from the rule. All of them draw
        /// their body after this, which is what hides each stub's inner end.
        ///
        /// SplitterStubHalfWidth is the palette's one stub width; it keeps its name because it is the
        /// same stub on every machine, and renaming a serialized field would silently drop the value
        /// out of Assets/Data/Palette.asset.</summary>
        private void AppendPortStubs(in MachineSnapshot machine, Vector2 centre, float innerRadius)
            => AppendPortStubs(machine.InMask, machine.OutMask, centre, innerRadius);

        /// <summary>The same stubs from one tile's masks, which is what a machine that stands on two tiles has
        /// to ask for: each of its lanes draws its own ports.</summary>
        private void AppendPortStubs(DirMask inMask, DirMask outMask, Vector2 centre, float innerRadius)
        {
            Palette.MachineLook look = Colors.Machines;

            for (int i = 0; i < Sides.Length; i++)
            {
                Dir side = Sides[i];
                bool inbound = inMask.Has(side);
                bool outbound = outMask.Has(side);
                if (!inbound && !outbound) continue;

                Vec2 side2 = side.ToVec();
                var away = new Vector2(side2.X, side2.Y);
                var stubCentre = centre + away * 0.5f * (1f - innerRadius);

                if (inbound)
                {
                    AppendLane(centre + away * 0.5f, centre + away * innerRadius,
                        look.SplitterStubHalfWidth, Colors.Belt);
                    AppendChevron(stubCentre, side.Opposite(), look.ChevronBack,
                        look.ChevronHalfWidth, look.ChevronLength, Colors.BeltArrow);
                }
                else
                {
                    AppendLane(centre + away * innerRadius, centre + away * 0.5f,
                        look.SplitterStubHalfWidth, Colors.Belt);
                    AppendChevron(stubCentre, side, look.ChevronBack,
                        look.ChevronHalfWidth, look.ChevronLength, Colors.BeltArrow);
                }
            }
        }

        /// <summary>Octagon body, barrel along Aim, then the round in its chamber. Draw order matters: barrel
        /// after body, badge last so it is never covered - and the badge <em>is</em> the chamber, so a gun with
        /// a round in hand shows the shape and a gun with nothing draws nothing at all.
        ///
        /// The one gun shares this path with any second one: the badge is the snapshot's, read by
        /// <see cref="MachineField"/> through <see cref="MachineReading.Badge"/>, because what the turret
        /// fires is whatever the factory fed it rather than a property of the gun.</summary>
        private void AppendTurret(in MachineSnapshot machine, float outlineWidth)
        {
            var centre = CellCentre(machine.Cell);
            VisualStyle style = Over(machine.Build);
            Color body = Damaged(FillOf(style, machine.Behavior), machine);

            if (IsSprite(style))
            {
                // The octagon is what stands on the ground; the barrel is the aiming readout and casts
                // nothing, exactly as it does on the mesh path.
                AppendShadow(_turretBody, centre + style.Offset);
                DrawSprite(style, centre, Damaged(Color.white, machine));
            }
            else
            {
                AppendBody(BodyOf(style, _turretBody), centre, body, OutlineOf(style),
                    BodyOutlineWidth(style, outlineWidth), slab: false);
            }

            // White-4: a round white head on the grey base; the barrel dark, with a red muzzle.
            AppendPolygon(_turretHead, centre, Color.white, Colors.Outline, outlineWidth * 0.6f);
            AppendBarrel(machine, centre, outlineWidth, Colors.Outline);

            // The chamber's round: what the line has loaded the gun with, drawn until the shot leaves. A gun
            // with nothing loaded draws no badge at all, which is the same news as the HUD's "starved" line
            // said in a picture - there is no last-round-to-grey-out any more, because a loaded chamber is
            // what the badge now means.
            AppendIcon(_roundIcons, machine.Shape, centre, null);

            // Quiet when armed or idle; highlight only when the turret is out of reach of every enemy route.
            if (!World.TurretReachesEnemies(machine.Cell, machine.Build))
            {
                float r = Colors.Machines.TurretRadius + 0.09f;
                AppendFeedbackRing(centre, r, 4f, Colors.Outline, 24);
                AppendFeedbackRing(centre, r, 2f, Colors.Jam, 24);
            }
        }

        /// <summary>One quad from the body centre out along the aim, normalized by the tick; a zero Aim
        /// (never saw an enemy) falls back to the rest direction. Takes the body's colour, so a
        /// re-skinned gun is one colour.</summary>
        private void AppendBarrel(in MachineSnapshot machine, Vector2 centre, float outlineWidth, Color body)
        {
            Vec2 aim = machine.Aim;
            Vector2 dir = new Vector2(aim.X, aim.Y);
            if (dir.sqrMagnitude < 1e-8f)
            {
                Vec2 rest = machine.Direction.ToVec();
                dir = new Vector2(rest.X, rest.Y);
            }
            var right = new Vector2(-dir.y, dir.x);

            Vector2 tip = centre + dir * Colors.Machines.BarrelLength;
            float halfWidth = Colors.Machines.BarrelHalfWidth;
            var nearRight = centre + right * halfWidth;
            var nearLeft = centre - right * halfWidth;
            var tipRight = tip + right * halfWidth;
            var tipLeft = tip - right * halfWidth;

            // Wound CCW: starting at the tip's left corner keeps every edge cross positive for
            // any aim angle, the same trick BeltRenderer's chevron uses.
            _barrel[0] = tipLeft;
            _barrel[1] = tipRight;
            _barrel[2] = nearRight;
            _barrel[3] = nearLeft;

            AppendPolygon(_barrel, Vector2.zero, body, Colors.Outline, outlineWidth);

            // The muzzle: a red square at the tip.
            float m = halfWidth * 1.3f;
            var muzzle = new[]
            {
                tip + (-dir - right) * m, tip + (dir - right) * m, tip + (dir + right) * m, tip + (-dir + right) * m,
            };
            AppendPolygon(muzzle, Vector2.zero, Colors.SpawnMarker, Colors.SpawnMarker, 0f);
        }

        /// <summary>A plain inset block in the machine-body colour, reddening as it is chewed; the
        /// silhouette is the whole readout.
        ///
        /// Only walls reach here: belts are also <see cref="BehaviorKind.None"/> but are not machines, so
        /// never appear in <see cref="MachineField.GetMachines"/>.</summary>
        private void AppendWall(in MachineSnapshot machine, float outlineWidth)
        {
            var centre = CellCentre(machine.Cell);
            VisualStyle style = Over(machine.Build);

            if (IsSprite(style))
            {
                AppendShadow(_wallBody, centre + style.Offset);
                DrawSprite(style, centre, Damaged(Color.white, machine));
                return;
            }

            AppendBody(BodyOf(style, _wallBody), centre,
                Damaged(FillOf(style, machine.Behavior), machine),
                OutlineOf(style), BodyOutlineWidth(style, outlineWidth));
        }

        /// <summary>
        /// The drain: an inset block with a pit in the middle and a lane in from every side. The lanes are
        /// the hubs' own stub-and-chevron, wired on all four sides whether or not a belt is there - a sink
        /// eats from every side at once and has no outlet, so a port that lit up per belt would say the
        /// machine had a state it does not have. They are also what points the arrowheads inward, which is
        /// the one thing the silhouette cannot say by itself.
        ///
        /// The pit is drawn dark rather than as a hole the ground shows through: at the far zoom a small
        /// square of ground colour reads as a gap in the floor, while a black square reads as "nothing comes
        /// out of here" at any size. Its pale lip is the same trick the outlines elsewhere play, and it is
        /// what keeps the pit from merging into the block when both are small.
        /// </summary>
        private void AppendSink(in MachineSnapshot machine, float outlineWidth)
        {
            var centre = CellCentre(machine.Cell);
            VisualStyle style = Over(machine.Build);
            Palette.MachineLook look = Colors.Machines;

            if (IsSprite(style))
            {
                AppendShadow(_sinkBody, centre + style.Offset);
                DrawSprite(style, centre, Damaged(Color.white, machine));
            }
            else
            {
                AppendBody(BodyOf(style, _sinkBody), centre,
                    Damaged(FillOf(style, machine.Behavior), machine),
                    OutlineOf(style), BodyOutlineWidth(style, outlineWidth));
            }

            AppendPortStubs(DirMask.All, DirMask.None, centre, look.SinkHoleHalfSize);
            AppendPolygon(_sinkHole, centre, Colors.Outline, Colors.Jam, outlineWidth * 0.85f);

            // Crossed disposal / shredder X inside the pit so it reads unmistakably as a trash/destroy unit.
            float arm = look.SinkHoleHalfSize * 0.62f;
            float stroke = outlineWidth * 0.65f;
            AppendLane(centre + new Vector2(-arm, -arm), centre + new Vector2(arm, arm), stroke, Colors.Jam);
            AppendLane(centre + new Vector2(-arm, arm), centre + new Vector2(arm, -arm), stroke, Colors.Jam);
        }

        private void AppendChevron(Int2 cell, Dir direction, Color color)        {
            Vec2 forward2 = direction.ToVec();
            var forward = new Vector2(forward2.X, forward2.Y);
            var centre = CellCentre(cell) + forward * Colors.Machines.ChevronOffset;

            Palette.MachineLook look = Colors.Machines;
            AppendChevron(centre, direction, look.ChevronBack, look.ChevronHalfWidth,
                look.ChevronLength, color);
        }
    }
}
