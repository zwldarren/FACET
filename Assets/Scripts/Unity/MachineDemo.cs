using System.Collections.Generic;
using Facet.Core;
using UnityEngine;
using UnityEngine.UI;

namespace Facet.Game
{
    /// <summary>
    /// A looping picture of one building at work: a strip of map with real belt tracks, the building's actual
    /// top-down silhouette (cutter fork with blade &amp; port arrows, hexagon operator, bridge pipe over a crossing
    /// belt, splitter hub, apex-pointing sorter triangle, octagon turret with barrel &amp; chamber, sink pit), and
    /// items riding through it accurately. It plays like a short GIF in both the lesson popup
    /// (<see cref="TutorialCoachView"/>) and the build bar hover card (<see cref="HudView"/>).
    /// </summary>
    public sealed class MachineDemo
    {
        /// <summary>One item's ride through the demo strip.</summary>
        private readonly struct Ride
        {
            public readonly Shape In;
            public readonly Shape Out;
            public readonly int InLane;
            public readonly int OutLane;

            /// <summary>When in the loop this ride starts, as a fraction of the loop.</summary>
            public readonly float Start;

            /// <summary>If true, the item rides visibly across the middle (Pipe) instead of hiding inside.</summary>
            public readonly bool OverBridge;

            /// <summary>If true, the item rides vertically top-to-bottom along the crossing belt (Pipe).</summary>
            public readonly bool Crossing;

            public Ride(Shape inShape, int inLane, Shape outShape, int outLane, float start,
                bool overBridge = false, bool crossing = false)
            {
                In = inShape;
                InLane = inLane;
                Out = outShape;
                OutLane = outLane;
                Start = start;
                OverBridge = overBridge;
                Crossing = crossing;
            }
        }

        private readonly struct BeltSeg
        {
            public readonly float X;
            public readonly float Y;
            public readonly float W;
            public readonly float H;
            public readonly bool Vertical;

            public BeltSeg(float x, float y, float w, float h, bool vertical)
            {
                X = x;
                Y = y;
                W = w;
                H = h;
                Vertical = vertical;
            }
        }

        private static readonly Shape FullCircle = Shape.Full(Quad.Circle);
        private static readonly Shape FullSquare = Shape.Full(Quad.Square);
        private static readonly Shape TopCircle = Shape.Of(Quad.Circle, Quad.Circle, Quad.Empty, Quad.Empty);
        private static readonly Shape BottomCircle = Shape.Of(Quad.Empty, Quad.Empty, Quad.Circle, Quad.Circle);
        private static readonly Shape RightCircle = Shape.Of(Quad.Empty, Quad.Circle, Quad.Circle, Quad.Empty);
        private static readonly Shape BottomSquare = Shape.Of(Quad.Empty, Quad.Empty, Quad.Square, Quad.Square);
        private static readonly Shape CircleOverSquare = Shape.Of(Quad.Circle, Quad.Circle, Quad.Square, Quad.Square);

        /// <summary>Seconds one loop takes.</summary>
        private const float Loop = 2.8f;

        /// <summary>Design height of the strip at 720p, in the lesson popup.</summary>
        public const float Height = 96f;

        private const float LaneGap = 24f;
        private const float ItemSize = 20f;

        private readonly Palette _palette;
        private readonly HudIcons _icons;
        private readonly Dictionary<BuildKind, Texture2D> _sprites = new Dictionary<BuildKind, Texture2D>();
        private Texture2D _enemyTexture;

        private RectTransform _root;
        private HudBox _ground;

        // Belt layer: rails behind beds, plus direction chevrons.
        private readonly List<HudBox> _beltRails = new List<HudBox>();
        private readonly List<HudBox> _beltBeds = new List<HudBox>();
        private readonly List<HudBox> _beltTicks = new List<HudBox>();
        private readonly List<BeltSeg> _segs = new List<BeltSeg>();

        // Real rasterised building sprite (replaces the old labelled rectangle).
        private RawImage _machineImage;

        // Turret extras: chamber badge, animated shot, and real enemy with weakness badge.
        private RawImage _chamberBadge;
        private HudBox _shot;
        private RawImage _enemyImage;
        private RawImage _enemyBadge;

        // Moving items (direct children of _root named "item0", "item1", ...).
        private readonly List<RawImage> _items = new List<RawImage>();

        private BuildKind _kind;
        private bool _ridesBuilt;
        private Ride[] _rides = new Ride[0];

        public MachineDemo(Palette palette, HudIcons icons)
        {
            _palette = palette;
            _icons = icons;
        }

        /// <summary>Does this building have a demo? Every building the bar offers does; the retired ones do not.</summary>
        public static bool Covers(BuildKind kind)
        {
            switch (kind)
            {
                case BuildKind.Belt:
                case BuildKind.Cutter:
                case BuildKind.Rotator:
                case BuildKind.Stacker:
                case BuildKind.Pipe:
                case BuildKind.Splitter:
                case BuildKind.Turret:
                case BuildKind.Sink:
                    return true;
                default:
                    return false;
            }
        }

        public RectTransform Root => _root;

        public bool Shown => _root != null && _root.gameObject.activeSelf;

        public void Build(RectTransform parent)
        {
            _root = Node(parent, "demo");
            _ground = HudUi.AdoptRound(ImageNode(_root, "ground"), _palette.Platform, 1f);   // White-4: a square patch of map
            Stretch(_ground.Image.rectTransform);

            // Containers keep z-order deterministic: belts under machine under items.
            _machineImage = RawImageNode(_root, "machine");
            _chamberBadge = RawImageNode(_root, "chamber");
            _shot = HudUi.AdoptRound(ImageNode(_root, "shot"), _palette.CircleMineral, 3f);
            _enemyImage = RawImageNode(_root, "enemy");
            _enemyBadge = RawImageNode(_root, "enemyBadge");

            _machineImage.gameObject.SetActive(false);
            _chamberBadge.gameObject.SetActive(false);
            _shot.Image.gameObject.SetActive(false);
            _enemyImage.gameObject.SetActive(false);
            _enemyBadge.gameObject.SetActive(false);

            _root.gameObject.SetActive(false);
        }

        public void Hide()
        {
            if (_root != null) _root.gameObject.SetActive(false);
        }

        public void Dispose()
        {
            foreach (Texture2D tex in _sprites.Values) Free(tex);
            _sprites.Clear();
            Free(_enemyTexture);
            _enemyTexture = null;
        }

        /// <summary>The popup's strip, at its design height.</summary>
        public void Show(BuildKind kind, float x, float yFromTop, float width, float scale, string machineName)
            => Show(kind, x, yFromTop, width, Height * scale, scale, machineName);

        /// <summary>Lay the strip into a box (top-left, in the parent's pixels) and play the frame for now.</summary>
        public void Show(BuildKind kind, float x, float yFromTop, float width, float height, float scale,
            string machineName)
        {
            if (_root == null) return;

            if (kind != _kind || !_ridesBuilt)
            {
                _kind = kind;
                _rides = RidesFor(kind);
                _ridesBuilt = true;
            }

            _root.gameObject.SetActive(true);
            Place(_root, x, yFromTop, width, height);

            float fit = Mathf.Min(1f, height / (Height * scale));
            float mid = height * 0.5f;
            float lane = Mathf.Min(LaneGap * scale * fit, height * 0.25f);
            float size = ItemSize * scale * Mathf.Max(0.78f, fit);
            float tile = Mathf.Min(lane * 2f, height * 0.58f);
            float beltH = Mathf.Max(6f * scale * fit, tile * 0.30f);
            float margin = 8f * scale;
            float cx = width * 0.5f;

            // Compute machine box matching real proportions:
            // Cutter is 1 tile wide x 2 tiles tall (spanning lanes -1 and +1);
            // Pipe is 2 tiles wide (bed + bridge over the crossing belt);
            // all other machines are 1x1 tiles.
            float machineW, machineH;
            if (_kind == BuildKind.Cutter || _kind == BuildKind.Splitter)
            {
                machineW = tile * 0.96f;
                machineH = lane * 2f + tile * 0.84f;
                machineH = Mathf.Min(machineH, height - 6f * scale);
            }
            else if (_kind == BuildKind.Pipe)
            {
                machineW = tile * 2.65f;
                machineH = tile * 0.90f;
            }
            else
            {
                machineW = tile;
                machineH = tile;
            }

            float machineX = cx - machineW * 0.5f;
            float machineY = mid - machineH * 0.5f;
            bool belt = _kind == BuildKind.Belt;

            // ---- 1. Real belt tracks (with rails + flow ticks) ----
            _segs.Clear();
            BuildBelts(width, height, mid, lane, cx, machineX, machineW, beltH, margin);
            DrawBelts(scale * fit);

            // ---- 2. Real building visual ----
            _machineImage.gameObject.SetActive(!belt);
            if (!belt)
            {
                _machineImage.texture = SpriteFor(_kind);
                Place(_machineImage.rectTransform, machineX, machineY, machineW, machineH);
            }

            // ---- 3. Turret chamber, animated shot, and real Runner enemy ----
            bool turret = _kind == BuildKind.Turret;
            _chamberBadge.gameObject.SetActive(turret);
            _enemyImage.gameObject.SetActive(turret);
            _enemyBadge.gameObject.SetActive(turret);
            _shot.Image.gameObject.SetActive(turret);

            float stopShort = 0f;
            if (turret)
            {
                float enemySize = tile * 0.78f;
                float enemyX = width - enemySize - margin * 1.4f;
                float enemyY = mid - enemySize * 0.5f;
                stopShort = width - enemyX + 4f * scale;

                // Chamber badge sits at the turret octagon's centre.
                float badgeSize = size * 0.78f;
                ApplyIcon(_chamberBadge, TopCircle);
                Place(_chamberBadge.rectTransform, cx - badgeSize * 0.5f, mid - badgeSize * 0.5f,
                    badgeSize, badgeSize);

                // Runner enemy on the right with a TopCircle weakness badge.
                _enemyImage.texture = EnemySprite();
                float shotPhase = Mathf.Repeat(Time.unscaledTime / (Loop * 0.5f), 1f);
                bool hit = shotPhase > 0.82f;
                float hitScale = hit ? 1.08f : 1f;
                float es = enemySize * hitScale;
                Place(_enemyImage.rectTransform, enemyX - (es - enemySize) * 0.5f,
                    enemyY - (es - enemySize) * 0.5f, es, es);
                _enemyImage.color = hit ? Color.Lerp(Color.white, _palette.HudText, 0.35f) : Color.white;

                float ebSize = badgeSize * 0.92f;
                ApplyIcon(_enemyBadge, TopCircle);
                Place(_enemyBadge.rectTransform,
                    enemyX + (enemySize - ebSize) * 0.5f,
                    enemyY + (enemySize - ebSize) * 0.5f, ebSize, ebSize);

                // Shot flying from barrel tip to enemy.
                float barrelTipX = machineX + machineW * 0.94f;
                float targetX = enemyX + enemySize * 0.35f;
                float shotK = Mathf.Clamp01(shotPhase / 0.85f);
                float shotSize = Mathf.Max(5f * scale, size * 0.30f);
                Place(_shot.Image.rectTransform,
                    Mathf.Lerp(barrelTipX, targetX, shotK) - shotSize * 0.5f,
                    mid - shotSize * 0.5f, shotSize, shotSize);
                _shot.Image.gameObject.SetActive(shotPhase <= 0.88f);
            }

            // ---- 4. Moving shapes ----
            PlayRides(width, height, mid, lane, cx, machineX, machineW, size, belt, stopShort);

            // Keep z-order clean: ground -> belts -> crossing items -> machine -> chamber/shot/enemy -> normal items.
            _ground.Image.rectTransform.SetAsFirstSibling();
            int z = 1;
            for (int i = 0; i < _beltRails.Count; i++)
                if (_beltRails[i].Image.gameObject.activeSelf) _beltRails[i].Image.rectTransform.SetSiblingIndex(z++);
            for (int i = 0; i < _beltBeds.Count; i++)
                if (_beltBeds[i].Image.gameObject.activeSelf) _beltBeds[i].Image.rectTransform.SetSiblingIndex(z++);
            for (int i = 0; i < _beltTicks.Count; i++)
                if (_beltTicks[i].Image.gameObject.activeSelf) _beltTicks[i].Image.rectTransform.SetSiblingIndex(z++);

            // For Pipe, crossing belt items sit UNDER the pipe bridge while bridged items sit OVER it.
            if (_kind == BuildKind.Pipe)
            {
                for (int i = 0; i < _items.Count; i++)
                    if (_items[i].gameObject.activeSelf && i < _rides.Length && _rides[i].Crossing)
                        _items[i].rectTransform.SetSiblingIndex(z++);
            }

            if (_machineImage.gameObject.activeSelf) _machineImage.rectTransform.SetSiblingIndex(z++);
            if (_chamberBadge.gameObject.activeSelf) _chamberBadge.rectTransform.SetSiblingIndex(z++);
            if (_enemyImage.gameObject.activeSelf) _enemyImage.rectTransform.SetSiblingIndex(z++);
            if (_enemyBadge.gameObject.activeSelf) _enemyBadge.rectTransform.SetSiblingIndex(z++);
            if (_shot.Image.gameObject.activeSelf) _shot.Image.rectTransform.SetSiblingIndex(z++);
            for (int i = 0; i < _items.Count; i++)
            {
                if (!_items[i].gameObject.activeSelf) continue;
                if (_kind == BuildKind.Pipe && i < _rides.Length && _rides[i].Crossing) continue;
                _items[i].rectTransform.SetSiblingIndex(z++);
            }
        }

        private void BuildBelts(float width, float height, float mid, float lane, float cx,
            float machineX, float machineW, float beltH, float margin)
        {
            float rightStart = machineX + machineW;
            float leftLen = Mathf.Max(0f, machineX - margin);
            float rightLen = Mathf.Max(0f, width - rightStart - margin);

            switch (_kind)
            {
                case BuildKind.Belt:
                    AddHoriz(margin, mid, width - margin * 2f, beltH);
                    break;

                case BuildKind.Cutter:
                    // Real Cutter facing East: 1 input into the UPPER (primary) lane's back,
                    // 2 outputs leaving the front of BOTH the upper and lower lanes.
                    AddHoriz(margin, mid - lane, leftLen + 2f, beltH);
                    AddHoriz(rightStart - 2f, mid - lane, rightLen + 2f, beltH);
                    AddHoriz(rightStart - 2f, mid + lane, rightLen + 2f, beltH);
                    break;

                case BuildKind.Rotator:
                    AddHoriz(margin, mid, leftLen + 2f, beltH);
                    AddHoriz(rightStart - 2f, mid, rightLen + 2f, beltH);
                    break;

                case BuildKind.Stacker:
                    // Real 1-tile Stacker: two belts enter from upper-left & lower-left and turn into
                    // the top & bottom sides of the hexagon; one belt exits straight out the right.
                    AddHoriz(margin, mid - lane, cx - margin + beltH * 0.5f, beltH);
                    AddVert(cx, mid - lane, lane, beltH);
                    AddHoriz(margin, mid + lane, cx - margin + beltH * 0.5f, beltH);
                    AddVert(cx, mid, lane, beltH);
                    AddHoriz(rightStart - 2f, mid, rightLen + 2f, beltH);
                    break;

                case BuildKind.Pipe:
                    // Vertical crossing belt running directly under the middle span of the 3-tile pipe bridge.
                    AddVert(cx, 4f, height - 8f, beltH);
                    AddHoriz(margin, mid, leftLen + 4f, beltH);
                    AddHoriz(rightStart - 4f, mid, rightLen + 4f, beltH);
                    break;

                case BuildKind.Splitter:
                    // 1x2 across-the-flow balancer facing East: 1 belt enters upper-left back,
                    // 2 belts leave upper-right and lower-right front.
                    AddHoriz(margin, mid - lane, leftLen + 2f, beltH);
                    AddHoriz(rightStart - 2f, mid - lane, rightLen + 2f, beltH);
                    AddHoriz(rightStart - 2f, mid + lane, rightLen + 2f, beltH);
                    break;

                case BuildKind.Turret:
                    // Input belt feeds the turret from the left; rounds are fired across open ground to the enemy.
                    AddHoriz(margin, mid, leftLen + 2f, beltH);
                    break;

                case BuildKind.Sink:
                    // Belt feeds into the sink from the left; nothing comes out.
                    AddHoriz(margin, mid, leftLen + 2f, beltH);
                    break;
            }
        }

        private void AddHoriz(float x, float centreY, float length, float beltH)
        {
            if (length <= 0f) return;
            _segs.Add(new BeltSeg(x, centreY - beltH * 0.5f, length, beltH, vertical: false));
        }

        private void AddVert(float centreX, float y, float length, float beltH)
        {
            if (length <= 0f) return;
            _segs.Add(new BeltSeg(centreX - beltH * 0.5f, y, beltH, length, vertical: true));
        }

        private void DrawBelts(float scale)
        {
            float railPad = Mathf.Max(1.5f, 2.2f * scale);
            int ticksUsed = 0;
            float scroll = Mathf.Repeat(Time.unscaledTime * 22f * scale, 14f * scale);

            for (int i = 0; i < _segs.Count; i++)
            {
                BeltSeg s = _segs[i];
                HudBox rail = BoxAt(_beltRails, "rail", _palette.BeltRail, 3f, i);
                HudBox bed = BoxAt(_beltBeds, "bed", _palette.Belt, 2f, i);

                rail.Image.gameObject.SetActive(true);
                bed.Image.gameObject.SetActive(true);

                if (s.Vertical)
                {
                    Place(rail.Image.rectTransform, s.X - railPad, s.Y, s.W + railPad * 2f, s.H);
                    Place(bed.Image.rectTransform, s.X, s.Y, s.W, s.H);
                }
                else
                {
                    Place(rail.Image.rectTransform, s.X, s.Y - railPad, s.W, s.H + railPad * 2f);
                    Place(bed.Image.rectTransform, s.X, s.Y, s.W, s.H);

                    // Subtle scrolling flow dashes along horizontal belts so direction reads effortlessly.
                    float step = 14f * scale;
                    float tickW = Mathf.Max(2f, 3.5f * scale);
                    float tickH = Mathf.Max(2f, s.H * 0.42f);
                    for (float dx = scroll; dx < s.W - tickW; dx += step)
                    {
                        HudBox tick = BoxAt(_beltTicks, "tick", _palette.BeltArrow, 1f, ticksUsed++);
                        tick.Image.gameObject.SetActive(true);
                        Place(tick.Image.rectTransform, s.X + dx, s.Y + (s.H - tickH) * 0.5f, tickW, tickH);
                    }
                }
            }

            for (int i = _segs.Count; i < _beltRails.Count; i++) _beltRails[i].Image.gameObject.SetActive(false);
            for (int i = _segs.Count; i < _beltBeds.Count; i++) _beltBeds[i].Image.gameObject.SetActive(false);
            for (int i = ticksUsed; i < _beltTicks.Count; i++) _beltTicks[i].Image.gameObject.SetActive(false);
        }

        private void PlayRides(float width, float height, float mid, float lane, float cx,
            float machineX, float machineW, float size, bool belt, float stopShort)
        {
            float t = Time.unscaledTime / Loop;
            int shown = 0;

            for (int r = 0; r < _rides.Length; r++)
            {
                Ride ride = _rides[r];
                float p = Mathf.Repeat(t - ride.Start, 1f);

                float ix, iy;
                float itemScale = 1f;
                Shape shape;

                if (ride.Crossing)
                {
                    // Vertical item riding along the crossing belt underneath the middle span of the Pipe.
                    shape = ride.In;
                    ix = cx - size * 0.5f;
                    iy = Mathf.Lerp(-size * 0.4f, height - size * 0.6f, p);
                }
                else if (belt || ride.OverBridge)
                {
                    shape = ride.In;
                    ix = Mathf.Lerp(4f, width - size - 4f, p);
                    iy = mid - size * 0.5f;
                }
                else if (_kind == BuildKind.Turret)
                {
                    // Rounds ride in on the left belt and feed the turret chamber (shots are drawn separately).
                    if (p > 0.72f) continue;
                    float k = p / 0.72f;
                    shape = ride.In;
                    ix = Mathf.Lerp(4f, machineX - size * 0.35f, k);
                    iy = mid - size * 0.5f;
                }
                else if (_kind == BuildKind.Sink)
                {
                    // Items ride into the sink and shrink into its central pit.
                    if (p > 0.80f) continue;
                    float k = p / 0.80f;
                    shape = ride.In;
                    ix = Mathf.Lerp(4f, cx - size * 0.5f, k);
                    iy = mid - size * 0.5f;
                    if (k > 0.68f) itemScale = Mathf.Lerp(1f, 0.25f, (k - 0.68f) / 0.32f);
                }
                else
                {
                    // 0..0.44 riding in, 0.44..0.56 inside machine, 0.56..1.0 riding out.
                    if (p > 0.44f && p < 0.56f) continue;

                    bool coming = p <= 0.44f;
                    float k = coming ? p / 0.44f : (p - 0.56f) / 0.44f;
                    shape = coming ? ride.In : ride.Out;
                    if (shape.IsEmpty) continue;

                    if (coming)
                    {
                        if (_kind == BuildKind.Stacker)
                        {
                            // Ride right along upper/lower lane, then turn vertically into the 1-tile hexagon.
                            if (k < 0.75f)
                            {
                                float hk = k / 0.75f;
                                ix = Mathf.Lerp(4f, cx - size * 0.5f, hk);
                                iy = mid + ride.InLane * lane - size * 0.5f;
                            }
                            else
                            {
                                float vk = (k - 0.75f) / 0.25f;
                                ix = cx - size * 0.5f;
                                iy = Mathf.Lerp(mid + ride.InLane * lane, mid, vk) - size * 0.5f;
                            }
                        }
                        else
                        {
                            ix = Mathf.Lerp(4f, machineX - size * 0.35f, k);
                            iy = mid + ride.InLane * lane - size * 0.5f;
                        }
                    }
                    else
                    {
                        bool verticalOut = false;
                        if (verticalOut)
                        {
                            // Exit vertically out of the top/bottom port, then turn right along the lane.
                            if (k < 0.25f)
                            {
                                float vk = k / 0.25f;
                                ix = cx - size * 0.5f;
                                iy = Mathf.Lerp(mid, mid + ride.OutLane * lane, vk) - size * 0.5f;
                            }
                            else
                            {
                                float hk = (k - 0.25f) / 0.75f;
                                ix = Mathf.Lerp(cx - size * 0.5f, width - size - 4f, hk);
                                iy = mid + ride.OutLane * lane - size * 0.5f;
                            }
                        }
                        else
                        {
                            ix = Mathf.Lerp(machineX + machineW - size * 0.65f, width - size - 4f - stopShort, k);
                            iy = mid + ride.OutLane * lane - size * 0.5f;
                        }
                    }
                }

                if (shape.IsEmpty) continue;

                RawImage item = ItemAt(shown++);
                ApplyIcon(item, shape);
                float drawSize = size * itemScale;
                Place(item.rectTransform, ix + (size - drawSize) * 0.5f, iy + (size - drawSize) * 0.5f,
                    drawSize, drawSize);
            }

            for (int i = shown; i < _items.Count; i++) _items[i].gameObject.SetActive(false);
        }

        private void ApplyIcon(RawImage target, Shape shape)
        {
            HudIcons.Icon icon = _icons.Whole(shape);
            target.texture = icon.Texture;
            target.uvRect = icon.Uv;
            target.gameObject.SetActive(icon.Valid);
        }

        private static Ride[] RidesFor(BuildKind kind)
        {
            switch (kind)
            {
                case BuildKind.Belt:
                    return new[]
                    {
                        new Ride(FullCircle, 0, FullCircle, 0, 0f),
                        new Ride(FullSquare, 0, FullSquare, 0, 0.5f),
                    };

                case BuildKind.Splitter:
                    // 1x2 balancer: items enter upper-left (-1) and alternate exiting upper-right (-1) and lower-right (+1).
                    return new[]
                    {
                        new Ride(FullCircle, -1, FullCircle, -1, 0f),
                        new Ride(FullCircle, -1, FullCircle, 1, 0.5f),
                    };

                // Real Cutter facing East: FullCircle enters the UPPER (primary) lane,
                // TopCircle continues straight out the UPPER lane, BottomCircle leaves out the LOWER lane.
                case BuildKind.Cutter:
                    return new[]
                    {
                        new Ride(FullCircle, -1, TopCircle, -1, 0f),
                        new Ride(Shape.None, -1, BottomCircle, 1, 0f),
                    };

                case BuildKind.Rotator:
                    return new[] { new Ride(TopCircle, 0, RightCircle, 0, 0f) };

                case BuildKind.Stacker:
                    return new[]
                    {
                        new Ride(TopCircle, -1, CircleOverSquare, 0, 0f),
                        new Ride(BottomSquare, 1, Shape.None, 0, 0f),
                    };

                // Real Pipe: FullCircle rides visibly OVER the bridge while FullSquare crosses underneath.
                case BuildKind.Pipe:
                    return new[]
                    {
                        new Ride(FullSquare, 0, FullSquare, 0, 0.2f, crossing: true),
                        new Ride(FullCircle, 0, FullCircle, 0, 0f, overBridge: true),
                        new Ride(FullCircle, 0, FullCircle, 0, 0.5f, overBridge: true),
                    };

                case BuildKind.Turret:
                    return new[]
                    {
                        new Ride(TopCircle, 0, Shape.None, 0, 0f),
                        new Ride(TopCircle, 0, Shape.None, 0, 0.5f),
                    };

                case BuildKind.Sink:
                    return new[]
                    {
                        new Ride(BottomCircle, 0, Shape.None, 0, 0f),
                        new Ride(FullSquare, 0, Shape.None, 0, 0.5f),
                    };

                default:
                    return new Ride[0];
            }
        }

        // ---------------------------------------------------------------- real building sprites

        private Texture2D SpriteFor(BuildKind kind)
        {
            if (_sprites.TryGetValue(kind, out Texture2D cached) && cached != null) return cached;

            Texture2D tex = RasteriseMachine(kind);
            _sprites[kind] = tex;
            return tex;
        }

        private Texture2D EnemySprite()
        {
            if (_enemyTexture != null) return _enemyTexture;

            var r = new Raster(_palette, 64, 64);
            // Runner diamond/circle matching EnemyRenderer.
            r.Add(ProcMesh.Rounded(ProcMesh.RegularPolygon(4, 0.80f, 0f), 0.14f),
                _palette.RunnerBody, _palette.Outline, 0.09f);
            _enemyTexture = r.Bake("DemoEnemy");
            return _enemyTexture;
        }

        private Texture2D RasteriseMachine(BuildKind kind)
        {
            switch (kind)
            {
                case BuildKind.Cutter:
                {
                    // 1x2 vertical proportions (width=96, height=160) matching real East-facing Cutter.
                    var r = new Raster(_palette, 96, 160);
                    Color body = _palette.BodyColor(BehaviorKind.Cutter);
                    Color channel = Color.Lerp(body, _palette.Outline, 0.28f);

                    // Outer 2-tile rounded housing.
                    r.Add(Raster.Box(-0.84f, -0.92f, 0.84f, 0.92f, 0.14f), body, _palette.Outline, 0.085f);
                    // Upper (primary) and lower (displaced) lane channel beds.
                    r.Add(Raster.Box(-0.62f, 0.14f, 0.62f, 0.72f, 0.06f), channel, Color.clear, 0f);
                    r.Add(Raster.Box(-0.62f, -0.72f, 0.62f, -0.14f, 0.06f), channel, Color.clear, 0f);
                    // Dividing seam between the two lanes.
                    r.Add(Raster.Box(-0.66f, -0.04f, 0.66f, 0.04f), _palette.Outline, Color.clear, 0f);
                    // Cross-transfer slot from upper lane to lower lane.
                    r.Add(Raster.Box(-0.10f, -0.44f, 0.10f, 0.44f), channel, Color.clear, 0f);
                    // Prominent steel blade down the primary (upper) lane.
                    r.Add(Raster.Box(-0.46f, 0.36f, 0.46f, 0.50f), _palette.Outline, Color.clear, 0f);
                    r.Add(Raster.Box(-0.40f, 0.39f, 0.40f, 0.47f), _palette.MachineIdle, Color.clear, 0f);
                    // Input chevron on left (back) of primary lane + two output chevrons on right (front).
                    r.Add(Raster.Arrow(-0.62f, 0.43f, 0.13f, 0.26f), _palette.HudAccent, _palette.Outline, 0.02f);
                    r.Add(Raster.Arrow(0.62f, 0.43f, 0.13f, 0.26f), _palette.MachineIdle, _palette.Outline, 0.02f);
                    r.Add(Raster.Arrow(0.62f, -0.43f, 0.13f, 0.26f), _palette.MachineIdle, _palette.Outline, 0.02f);
                    return r.Bake("DemoCutter");
                }

                case BuildKind.Rotator:
                {
                    var r = new Raster(_palette, 96, 96);
                    Color body = _palette.BodyColor(BehaviorKind.Rotator);
                    // Port stubs (left in, right out).
                    r.Add(Raster.Box(-0.96f, -0.22f, -0.50f, 0.22f), _palette.Belt, _palette.Outline, 0.03f);
                    r.Add(Raster.Box(0.50f, -0.22f, 0.96f, 0.22f), _palette.Belt, _palette.Outline, 0.03f);
                    // Hexagon body.
                    r.Add(ProcMesh.Rounded(ProcMesh.RegularPolygon(6, 0.78f, 30f), 0.10f),
                        body, _palette.Outline, 0.08f);
                    // CW rotation arc cue.
                    const float end = -150f;
                    r.Add(Raster.Arc(0.36f, 120f, end, 0.11f), _palette.MachineIdle, _palette.Outline, 0.025f);
                    float rad = end * Mathf.Deg2Rad;
                    var tip = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad)) * 0.36f;
                    r.Add(Raster.Arrow(tip.x, tip.y, 0.16f, 0.30f, end - 90f),
                        _palette.MachineIdle, _palette.Outline, 0.025f);
                    return r.Bake("DemoRotator");
                }

                case BuildKind.Stacker:
                {
                    var r = new Raster(_palette, 96, 96);
                    Color body = _palette.BodyColor(BehaviorKind.Stacker);
                    // Port stubs: top in, bottom in, right out.
                    r.Add(Raster.Box(-0.22f, 0.50f, 0.22f, 0.96f), _palette.Belt, _palette.Outline, 0.03f);
                    r.Add(Raster.Box(-0.22f, -0.96f, 0.22f, -0.50f), _palette.Belt, _palette.Outline, 0.03f);
                    r.Add(Raster.Box(0.50f, -0.22f, 0.96f, 0.22f), _palette.Belt, _palette.Outline, 0.03f);
                    // Hexagon body.
                    r.Add(ProcMesh.Rounded(ProcMesh.RegularPolygon(6, 0.78f, 30f), 0.10f),
                        body, _palette.Outline, 0.08f);
                    // Subtle "+" merge mark in centre.
                    r.Add(Raster.Box(-0.28f, -0.07f, 0.28f, 0.07f), _palette.MachineIdle, Color.clear, 0f);
                    r.Add(Raster.Box(-0.07f, -0.28f, 0.07f, 0.28f), _palette.MachineIdle, Color.clear, 0f);
                    return r.Bake("DemoStacker");
                }

                case BuildKind.Pipe:
                {
                    // 3-tile wide bridge (entry bed on left, elevated rails + collars over the middle,
                    // exit bed on right).
                    var r = new Raster(_palette, 240, 80);
                    Color body = _palette.BodyColor(BehaviorKind.Pipe);
                    // Left entry tile bed + IN chevron.
                    r.Add(Raster.Box(-0.98f, -0.40f, -0.34f, 0.40f), _palette.BeltRail, Color.clear, 0f);
                    r.Add(Raster.Box(-0.98f, -0.30f, -0.34f, 0.30f), _palette.Belt, Color.clear, 0f);
                    r.Add(Raster.Arrow(-0.66f, 0f, 0.14f, 0.28f), _palette.HudAccent, Color.clear, 0f);
                    // Right exit tile bed + OUT chevron.
                    r.Add(Raster.Box(0.34f, -0.40f, 0.98f, 0.40f), _palette.BeltRail, Color.clear, 0f);
                    r.Add(Raster.Box(0.34f, -0.30f, 0.98f, 0.30f), _palette.Belt, Color.clear, 0f);
                    r.Add(Raster.Arrow(0.66f, 0f, 0.14f, 0.28f), body, Color.clear, 0f);
                    // Two parallel elevated bridge rails across the jumped middle tile.
                    r.Add(Raster.Box(-0.34f, 0.20f, 0.34f, 0.42f), body, _palette.Outline, 0.03f);
                    r.Add(Raster.Box(-0.34f, -0.42f, 0.34f, -0.20f), body, _palette.Outline, 0.03f);
                    // Two collars anchoring both ends of the middle bridge span.
                    r.Add(Raster.Box(-0.39f, -0.56f, -0.29f, 0.56f), body, _palette.Outline, 0.03f);
                    r.Add(Raster.Box(0.29f, -0.56f, 0.39f, 0.56f), body, _palette.Outline, 0.03f);
                    return r.Bake("DemoPipe");
                }

                case BuildKind.Splitter:
                {
                    // 1x2 vertical proportions (96x160) matching real East-facing Splitter balancer.
                    var r = new Raster(_palette, 96, 160);
                    Color body = _palette.BodyColor(BehaviorKind.Splitter);
                    Color channel = Color.Lerp(body, _palette.Outline, 0.28f);

                    r.Add(Raster.Box(-0.84f, -0.92f, 0.84f, 0.92f, 0.14f), body, _palette.Outline, 0.085f);
                    r.Add(Raster.Box(-0.62f, 0.14f, 0.62f, 0.72f, 0.06f), channel, Color.clear, 0f);
                    r.Add(Raster.Box(-0.62f, -0.72f, 0.62f, -0.14f, 0.06f), channel, Color.clear, 0f);
                    r.Add(Raster.Box(-0.28f, -0.46f, 0.28f, 0.46f), channel, Color.clear, 0f);

                    // Central cross-balance bar + diamond hub.
                    r.Add(Raster.Box(-0.11f, -0.44f, 0.11f, 0.44f), _palette.Outline, Color.clear, 0f);
                    r.Add(Raster.Box(-0.06f, -0.42f, 0.06f, 0.42f), _palette.MachineIdle, Color.clear, 0f);
                    r.Add(ProcMesh.RegularPolygon(4, 0.26f, 0f), _palette.MachineIdle, _palette.Outline, 0.04f);

                    // 2 IN chevrons on left (HudAccent), 2 OUT chevrons on right (MachineIdle).
                    r.Add(Raster.Arrow(-0.62f, 0.43f, 0.13f, 0.26f), _palette.HudAccent, _palette.Outline, 0.02f);
                    r.Add(Raster.Arrow(-0.62f, -0.43f, 0.13f, 0.26f), _palette.HudAccent, _palette.Outline, 0.02f);
                    r.Add(Raster.Arrow(0.62f, 0.43f, 0.13f, 0.26f), _palette.MachineIdle, _palette.Outline, 0.02f);
                    r.Add(Raster.Arrow(0.62f, -0.43f, 0.13f, 0.26f), _palette.MachineIdle, _palette.Outline, 0.02f);
                    return r.Bake("DemoSplitter");
                }

                case BuildKind.Turret:
                {
                    var r = new Raster(_palette, 96, 96);
                    Color body = _palette.BodyColor(BehaviorKind.Turret);
                    // Octagon turret body + barrel pointing right.
                    r.Add(ProcMesh.Rounded(ProcMesh.RegularPolygon(8, 0.72f), 0.08f),
                        body, _palette.Outline, 0.08f);
                    r.Add(Raster.Box(0.18f, -0.15f, 0.96f, 0.15f), body, _palette.Outline, 0.055f);
                    return r.Bake("DemoTurret");
                }

                case BuildKind.Sink:
                {
                    var r = new Raster(_palette, 96, 96);
                    Color body = _palette.BodyColor(BehaviorKind.Sink);
                    r.Add(ProcMesh.Rounded(ProcMesh.RegularPolygon(4, 0.76f * 1.4143f, 45f), 0.10f),
                        body, _palette.Outline, 0.08f);
                    // Central disposal pit with red hazard rim and shredder X.
                    r.Add(Raster.Box(-0.34f, -0.34f, 0.34f, 0.34f, 0.06f), _palette.Outline, _palette.Jam, 0.05f);
                    r.Add(Raster.Rotate(Raster.Box(-0.26f, -0.055f, 0.26f, 0.055f), 45f), _palette.Jam, Color.clear, 0f);
                    r.Add(Raster.Rotate(Raster.Box(-0.26f, -0.055f, 0.26f, 0.055f), -45f), _palette.Jam, Color.clear, 0f);
                    // Four inward arrows.
                    r.Add(Raster.Arrow(-0.56f, 0f, 0.14f, 0.24f, 0f), _palette.MachineIdle, Color.clear, 0f);
                    r.Add(Raster.Arrow(0.56f, 0f, 0.14f, 0.24f, 180f), _palette.MachineIdle, Color.clear, 0f);
                    r.Add(Raster.Arrow(0f, 0.56f, 0.14f, 0.24f, -90f), _palette.MachineIdle, Color.clear, 0f);
                    r.Add(Raster.Arrow(0f, -0.56f, 0.14f, 0.24f, 90f), _palette.MachineIdle, Color.clear, 0f);
                    return r.Bake("DemoSink");
                }

                default:
                {
                    var r = new Raster(_palette, 64, 64);
                    r.Add(Raster.Box(-0.75f, -0.75f, 0.75f, 0.75f, 0.12f),
                        _palette.MachineBody, _palette.Outline, 0.08f);
                    return r.Bake("DemoFallback");
                }
            }
        }

        // ---------------------------------------------------------------- lightweight polygon rasteriser

        private sealed class Raster
        {
            private readonly struct Mark
            {
                public readonly Vector2[] Points;
                public readonly Color Fill;
                public readonly Color Line;
                public readonly float Width;
                public readonly float MinX, MinY, MaxX, MaxY;

                public Mark(Vector2[] points, Color fill, Color line, float width)
                {
                    Points = points;
                    Fill = fill;
                    Line = line;
                    Width = width;
                    float minX = float.MaxValue, minY = float.MaxValue;
                    float maxX = float.MinValue, maxY = float.MinValue;
                    for (int i = 0; i < points.Length; i++)
                    {
                        Vector2 p = points[i];
                        if (p.x < minX) minX = p.x;
                        if (p.x > maxX) maxX = p.x;
                        if (p.y < minY) minY = p.y;
                        if (p.y > maxY) maxY = p.y;
                    }
                    MinX = minX;
                    MinY = minY;
                    MaxX = maxX;
                    MaxY = maxY;
                }

                public bool Contains(Vector2 p) => p.x >= MinX && p.x <= MaxX && p.y >= MinY && p.y <= MaxY;
            }

            private const int Supersample = 2;
            private readonly int _w;
            private readonly int _h;
            private readonly List<Mark> _marks = new List<Mark>(12);

            public Raster(Palette palette, int width, int height)
            {
                _w = width;
                _h = height;
            }

            public void Add(Vector2[] points, Color fill, Color line, float width)
            {
                if (points == null || points.Length < 3) return;
                _marks.Add(new Mark(points, fill, line, width));
            }

            public Texture2D Bake(string name)
            {
                var pixels = new Color32[_w * _h];
                for (int y = 0; y < _h; y++)
                {
                    for (int x = 0; x < _w; x++)
                    {
                        Color sum = Color.clear;
                        for (int sy = 0; sy < Supersample; sy++)
                        {
                            for (int sx = 0; sx < Supersample; sx++)
                            {
                                var p = new Vector2(
                                    ((x + (sx + 0.5f) / Supersample) / _w) * 2f - 1f,
                                    ((y + (sy + 0.5f) / Supersample) / _h) * 2f - 1f);
                                sum += Shade(p);
                            }
                        }
                        pixels[y * _w + x] = sum / (Supersample * Supersample);
                    }
                }

                var tex = new Texture2D(_w, _h, TextureFormat.RGBA32, true)
                {
                    name = "FACET/MachineDemo/" + name,
                    hideFlags = HideFlags.DontSave,
                    filterMode = UnityEngine.FilterMode.Trilinear,
                    wrapMode = TextureWrapMode.Clamp,
                };
                tex.SetPixels32(pixels);
                tex.Apply(true);
                return tex;
            }

            private Color Shade(Vector2 p)
            {
                Color c = Color.clear;
                for (int i = 0; i < _marks.Count; i++)
                {
                    Mark m = _marks[i];
                    if (!m.Contains(p) || !Inside(p, m.Points)) continue;
                    c = m.Width > 0f && m.Line.a > 0f && NearEdge(p, m) ? m.Line : m.Fill;
                }
                return c;
            }

            private static bool Inside(Vector2 p, Vector2[] pts)
            {
                bool inside = false;
                for (int i = 0, j = pts.Length - 1; i < pts.Length; j = i++)
                {
                    Vector2 a = pts[i], b = pts[j];
                    if ((a.y > p.y) == (b.y > p.y)) continue;
                    if (p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
                }
                return inside;
            }

            private static bool NearEdge(Vector2 p, Mark m)
            {
                Vector2[] pts = m.Points;
                for (int i = 0, j = pts.Length - 1; i < pts.Length; j = i++)
                {
                    Vector2 a = pts[j], b = pts[i];
                    Vector2 ab = b - a;
                    float len = ab.sqrMagnitude;
                    float t = len <= 0f ? 0f : Mathf.Clamp01(Vector2.Dot(p - a, ab) / len);
                    if (Vector2.Distance(p, a + ab * t) <= m.Width) return true;
                }
                return false;
            }

            public static Vector2[] Box(float xMin, float yMin, float xMax, float yMax, float corner = 0f)
            {
                float half = Mathf.Min(xMax - xMin, yMax - yMin) * 0.5f;
                if (corner > half) corner = half;
                var pts = new[]
                {
                    new Vector2(xMin, yMin),
                    new Vector2(xMax, yMin),
                    new Vector2(xMax, yMax),
                    new Vector2(xMin, yMax),
                };
                return corner <= 0f ? pts : ProcMesh.Rounded(pts, corner);
            }

            public static Vector2[] Rotate(Vector2[] pts, float degrees)
            {
                float rad = degrees * Mathf.Deg2Rad;
                float c = Mathf.Cos(rad);
                float s = Mathf.Sin(rad);
                var rotated = new Vector2[pts.Length];
                for (int i = 0; i < pts.Length; i++)
                {
                    Vector2 p = pts[i];
                    rotated[i] = new Vector2(p.x * c - p.y * s, p.x * s + p.y * c);
                }
                return rotated;
            }

            public static Vector2[] Arrow(float x, float y, float halfWidth, float length, float angleDeg = 0f)
            {
                float rad = angleDeg * Mathf.Deg2Rad;
                var fwd = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
                var right = new Vector2(-fwd.y, fwd.x);
                var baseC = new Vector2(x, y) - fwd * (length * 0.5f);
                var tip = new Vector2(x, y) + fwd * (length * 0.5f);
                return new[] { baseC + right * halfWidth, tip, baseC - right * halfWidth };
            }

            public static Vector2[] Arc(float radius, float startDeg, float endDeg, float width)
            {
                const int Segments = 14;
                var pts = new Vector2[(Segments + 1) * 2];
                float outer = radius + width * 0.5f;
                float inner = radius - width * 0.5f;
                for (int i = 0; i <= Segments; i++)
                {
                    float t = i / (float)Segments;
                    float a = Mathf.Lerp(startDeg, endDeg, t) * Mathf.Deg2Rad;
                    var d = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                    pts[i] = d * outer;
                    pts[pts.Length - 1 - i] = d * inner;
                }
                return pts;
            }
        }

        // ---------------------------------------------------------------- UI pooling & helpers

        private HudBox BoxAt(List<HudBox> pool, string prefix, Color color, float radius, int index)
        {
            while (pool.Count <= index)
                pool.Add(HudUi.AdoptRound(ImageNode(_root, prefix + pool.Count), color, radius));
            return pool[index];
        }

        private RawImage ItemAt(int index)
        {
            while (_items.Count <= index)
                _items.Add(RawImageNode(_root, "item" + _items.Count));
            return _items[index];
        }

        private static RectTransform Node(Transform parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return (RectTransform)go.transform;
        }

        private static RectTransform ImageNode(Transform parent, string name)
        {
            RectTransform rt = Node(parent, name);
            Image image = rt.gameObject.AddComponent<Image>();
            image.raycastTarget = false;
            return rt;
        }

        private static RawImage RawImageNode(Transform parent, string name)
        {
            RectTransform rt = Node(parent, name);
            RawImage image = rt.gameObject.AddComponent<RawImage>();
            image.raycastTarget = false;
            return image;
        }

        private static void Place(RectTransform rt, float x, float yFromTop, float width, float height)
        {
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, -yFromTop);
            rt.sizeDelta = new Vector2(width, height);
        }

        private static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        private static void Free(Texture2D texture)
        {
            if (texture == null) return;
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                Object.DestroyImmediate(texture);
                return;
            }
#endif
            Object.Destroy(texture);
        }
    }
}
