using System;
using System.Collections.Generic;
using Facet.Core;
using UnityEngine;

namespace Facet.Game
{
    /// <summary>
    /// The build bar's preview of each <see cref="BuildKind"/>: a small rasterised figure in the palette's
    /// own colours, silhouettes and item marks, showing what a click would place.
    ///
    /// Generated at runtime and cached per kind - the project ships no machine art, and a figure built from
    /// the palette's numbers cannot drift from the mesh. Figures are arranged for a 44-pixel key rather than
    /// copied from the world: a cutter's two-tile footprint would be unreadable at that size.
    /// </summary>
    public sealed class BuildIcons
    {
        /// <summary>A picture of one building: the texture and the region of it that is the figure.</summary>
        public readonly struct Icon
        {
            public readonly Texture2D Texture;
            public readonly Rect Uv;

            public Icon(Texture2D texture, Rect uv)
            {
                Texture = texture;
                Uv = uv;
            }

            public bool Valid => Texture != null;
        }

        /// <summary>Rasterised once, drawn at ~48-72 px; trilinear and mipmapped so the outlines stay crisp
        /// across 720p, 1080p and high-DPI displays.</summary>
        public const int Size = 128;

        /// <summary>Sub-pixel samples per texel: the edges are anti-aliased against the design-space
        /// polygons, not the pixel grid.</summary>
        private const int Supersample = 2;

        /// <summary>The plate's half-extent and corner radius, in design units (the figure spans -1..1).</summary>
        private const float PlateHalf = 0.96f;
        private const float PlateCorner = 0.16f;
        private static readonly bool NoPlate = false;

        /// <summary>Body outline width in design units - crisp dark edge separating silhouettes from the plate.</summary>
        private const float BodyOutline = 0.065f;

        /// <summary>Fine details draw thinner, or they become solid ink at this size.</summary>
        private const float DetailOutline = 0.028f;

        private readonly Palette _palette;

        /// <summary>Item marks at the radius a key can show, so a shape reads the same here and on a belt.</summary>
        private readonly ShapeIconSet _badges;

        /// <summary>One texture per (kind, behaviour): a content table may give a kind a different behaviour.</summary>
        private readonly Dictionary<int, Icon> _byKey = new Dictionary<int, Icon>();

        /// <summary>This figure's marks, back to front. Reused, so a bar of keys allocates nothing.</summary>
        private readonly List<Mark> _marks = new List<Mark>(12);
        private float _machineScale = 1f;
        private readonly Color32[] _pixels = new Color32[Size * Size];

        /// <summary>One opaque shape: a filled polygon with its own outline. Later marks cover earlier ones.</summary>
        private readonly struct Mark
        {
            public readonly Vector2[] Points;
            public readonly Color32 Fill;
            public readonly Color32 Line;
            public readonly float Width;

            /// <summary>The mark's box, so a sample outside it skips the polygon walk.</summary>
            public readonly float MinX, MinY, MaxX, MaxY;

            public Mark(Vector2[] points, Color32 fill, Color32 line, float width)
            {
                Points = points;
                Fill = fill;
                Line = line;
                Width = width;

                float minX = float.MaxValue, minY = float.MaxValue;
                float maxX = float.MinValue, maxY = float.MinValue;
                for (int i = 0; i < points.Length; i++)
                {
                    Vector2 point = points[i];
                    if (point.x < minX) minX = point.x;
                    if (point.x > maxX) maxX = point.x;
                    if (point.y < minY) minY = point.y;
                    if (point.y > maxY) maxY = point.y;
                }

                MinX = minX;
                MinY = minY;
                MaxX = maxX;
                MaxY = maxY;
            }

            public bool Contains(Vector2 p) => p.x >= MinX && p.x <= MaxX && p.y >= MinY && p.y <= MaxY;
        }

        public BuildIcons(Palette palette)
        {
            _palette = palette ?? throw new ArgumentNullException(nameof(palette));
            _badges = palette.ShapeIcons(0.20f, 0f);
        }

        /// <summary>The picture of one building, built on first ask and kept for the run. Invalid means the
        /// caller draws the key's words alone rather than a gap.</summary>
        public Icon Figure(BuildKind kind, BehaviorKind behavior)
        {
            int key = ((int)kind << 4) | ((int)behavior & 0xF);
            if (_byKey.TryGetValue(key, out Icon cached) && cached.Valid) return cached;

            _byKey[key] = Build(kind, behavior);
            return _byKey[key];
        }

        public void Dispose()
        {
            foreach (Icon icon in _byKey.Values)
                Free(icon.Texture);

            _byKey.Clear();
        }

        /// <summary>Free one picture the way the mode allows: outside play mode the Editor refuses
        /// <c>Destroy</c>, so a preview or a test would log an error per icon and leak every one.</summary>
        private static void Free(Texture2D texture)
        {
            if (texture == null) return;

#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                UnityEngine.Object.DestroyImmediate(texture);
                return;
            }
#endif

            UnityEngine.Object.Destroy(texture);
        }

        // ---------------------------------------------------------------- the figures

        private Icon Build(BuildKind kind, BehaviorKind behavior)
        {
            _marks.Clear();
            _machineScale = 1f;

            Plate();

            // The belt is the one key whose subject is not a machine: it is the ground a building stands on.
            if (kind == BuildKind.Belt)
            {
                Belt();
                return Bake("Belt");
            }

            switch (behavior)
            {
                case BehaviorKind.Cutter: Cutter(); break;
                case BehaviorKind.Rotator: Rotator(); break;
                case BehaviorKind.Stacker: Stacker(); break;
                case BehaviorKind.Pipe: Pipe(); break;
                case BehaviorKind.Splitter: Splitter(); break;
                case BehaviorKind.Turret: Turret(); break;
                case BehaviorKind.Sink: Sink(); break;
                default: Block(); break;   // the retired wall, or a behaviour with no picture yet
            }

            return Bake(kind.ToString());
        }

        /// <summary>The light map-toned ground every figure stands on, so dark machine silhouettes and cyan
        /// details stay crisp against both dark keys and the cyan selected key.</summary>
        private void Plate()
        {
            if (NoPlate) return;
            Color ground = Color.Lerp(_palette.Platform, _palette.Belt, 0.08f);
            Color edge = Color.Lerp(_palette.Platform, _palette.Outline, 0.22f);
            Add(RoundedSquare(PlateHalf, PlateCorner), ground, edge, 0.028f);
        }

        private void Belt()
        {
            // Wide conveyor strip with clear rails and three bold chevrons pointing east.
            Add(Box(-0.84f, -0.44f, 0.84f, 0.44f, 0.06f), _palette.BeltRail, _palette.Outline, DetailOutline);
            Add(Box(-0.82f, -0.31f, 0.82f, 0.31f, 0.03f), _palette.Belt, Color.clear, 0f);

            Add(Chevron(-0.46f, 0f, 0.24f, 0.28f, 0.10f), _palette.BeltArrow, Color.clear, 0f);
            Add(Chevron(0.00f, 0f, 0.24f, 0.28f, 0.10f), _palette.BeltArrow, Color.clear, 0f);
            Add(Chevron(0.46f, 0f, 0.24f, 0.28f, 0.10f), _palette.BeltArrow, Color.clear, 0f);
        }

        /// <summary>The fork: 1 input belt on upper-left, 2 output belts on the right, dark 1x2 housing,
        /// prominent bright steel cutting blade in the upper lane, and transfer cue to the lower lane.</summary>
        private void Cutter()
        {
            Color body = BodyColor(BehaviorKind.Cutter);
            Color channel = Color.Lerp(body, _palette.Outline, 0.35f);
            Color bright = Color.Lerp(_palette.Platform, Color.white, 0.5f);

            // 1 IN stub (upper-left) -> 2 OUT stubs (upper-right & lower-right) make the 1-to-2 fork instant.
            BeltStubH(-0.88f, -0.42f, 0.36f, 0.20f);
            BeltStubH(0.42f, 0.88f, 0.36f, 0.20f);
            BeltStubH(0.42f, 0.88f, -0.36f, 0.20f);

            // Tall 1x2 rounded housing.
            Add(Box(-0.46f, -0.78f, 0.46f, 0.78f, 0.12f), body, _palette.Outline, BodyOutline);

            // Upper (cutting) and lower (displaced half) lane channels + cross-transfer slot.
            Add(Box(-0.34f, 0.12f, 0.34f, 0.60f, 0.05f), channel, Color.clear, 0f);
            Add(Box(-0.34f, -0.60f, 0.34f, -0.12f, 0.05f), channel, Color.clear, 0f);
            Add(Box(-0.08f, -0.36f, 0.08f, 0.36f), channel, Color.clear, 0f);

            // Dividing seam between lanes.
            Add(Box(-0.36f, -0.03f, 0.36f, 0.03f), _palette.Outline, Color.clear, 0f);

            // High-contrast steel cutting blade across the upper lane.
            Add(Box(-0.28f, 0.27f, 0.28f, 0.45f, 0.03f), bright, _palette.Outline, DetailOutline);
            Add(Box(-0.22f, 0.34f, 0.22f, 0.38f), _palette.HudAccent, Color.clear, 0f);

            // Transfer arrow showing the second half shifting down to the lower exit lane.
            Add(Arrow(0f, -0.34f, 0.13f, 0.24f, -90f), _palette.MachineIdle, _palette.Outline, 0.015f);

            // Bold flow arrows on the external belt stubs (1 IN on left, 2 OUT on right).
            Add(Arrow(-0.68f, 0.36f, 0.11f, 0.20f), _palette.BeltArrow, Color.clear, 0f);
            Add(Arrow(0.68f, 0.36f, 0.11f, 0.20f), _palette.BeltArrow, Color.clear, 0f);
            Add(Arrow(0.68f, -0.36f, 0.11f, 0.20f), _palette.BeltArrow, Color.clear, 0f);
        }

        private void Rotator()
        {
            Color bright = Color.Lerp(_palette.Platform, _palette.MachineIdle, 0.35f);

            // Inline input & output belt stubs so it immediately reads as an inline belt operator.
            BeltStubH(-0.88f, -0.48f, 0f, 0.22f);
            BeltStubH(0.48f, 0.88f, 0f, 0.22f);
            Add(Arrow(-0.70f, 0f, 0.11f, 0.18f), _palette.BeltArrow, Color.clear, 0f);
            Add(Arrow(0.70f, 0f, 0.11f, 0.18f), _palette.BeltArrow, Color.clear, 0f);

            // Rounded hexagon operator body.
            Add(ProcMesh.Rounded(ProcMesh.RegularPolygon(6, 0.58f, 30f), 0.08f),
                BodyColor(BehaviorKind.Rotator), _palette.Outline, BodyOutline);

            // Bold clockwise rotation arc + large arrowhead.
            const float end = -135f;
            Add(Arc(0.28f, 130f, end, 0.115f), bright, _palette.Outline, DetailOutline);

            float radians = end * Mathf.Deg2Rad;
            var tip = new Vector2(Mathf.Cos(radians), Mathf.Sin(radians)) * 0.28f;
            Add(Arrow(tip.x, tip.y, 0.16f, 0.30f, end - 90f), bright, _palette.Outline, DetailOutline);
        }

        private void Stacker()
        {
            // 2 vertical input belt stubs (top & bottom) + 1 output belt stub (right) showing 2-into-1 merge.
            BeltStubV(0f, 0.48f, 0.88f, 0.22f);
            BeltStubV(0f, -0.88f, -0.48f, 0.22f);
            BeltStubH(0.48f, 0.88f, 0f, 0.22f);
            Add(Arrow(0f, 0.70f, 0.11f, 0.18f, -90f), _palette.BeltArrow, Color.clear, 0f);
            Add(Arrow(0f, -0.70f, 0.11f, 0.18f, 90f), _palette.BeltArrow, Color.clear, 0f);
            Add(Arrow(0.70f, 0f, 0.11f, 0.18f, 0f), _palette.BeltArrow, Color.clear, 0f);

            // Rounded hexagon operator body.
            Add(ProcMesh.Rounded(ProcMesh.RegularPolygon(6, 0.58f, 30f), 0.08f),
                BodyColor(BehaviorKind.Stacker), _palette.Outline, BodyOutline);

            // Crisp stacked dual-mineral badge: circle half over square half.
            Badge(Shape.Of(Quad.Circle, Quad.Circle, Quad.Square, Quad.Square), 0.32f, 0f, 0f);
        }

        private void Pipe()
        {
            Color body = BodyColor(BehaviorKind.Pipe);
            Color shadow = new Color(0.06f, 0.07f, 0.09f, 1f);

            // Vertical crossing belt running UNDER the bridge so the over-crossing function is instant.
            BeltStubV(0f, -0.86f, 0.86f, 0.24f);
            Add(Chevron(0f, 0.58f, 0.13f, 0.16f, 0.06f, -90f), _palette.BeltArrow, Color.clear, 0f);
            Add(Chevron(0f, -0.58f, 0.13f, 0.16f, 0.06f, -90f), _palette.BeltArrow, Color.clear, 0f);

            // Left entry & right exit horizontal belt beds.
            BeltStubH(-0.88f, -0.34f, 0f, 0.24f);
            BeltStubH(0.34f, 0.88f, 0f, 0.24f);
            Add(Arrow(-0.62f, 0f, 0.11f, 0.20f), _palette.BeltArrow, Color.clear, 0f);
            Add(Arrow(0.62f, 0f, 0.11f, 0.20f), _palette.BeltArrow, Color.clear, 0f);

            // Subtle shadow under the elevated bridge span over the vertical belt.
            Add(Box(-0.32f, -0.38f, 0.32f, 0.26f), Color.Lerp(_palette.Belt, shadow, 0.45f), Color.clear, 0f);

            // Elevated bridge rails + bright accent centerlines + sturdy end collars.
            Add(Box(-0.36f, 0.15f, 0.36f, 0.34f), body, _palette.Outline, DetailOutline);
            Add(Box(-0.36f, -0.34f, 0.36f, -0.15f), body, _palette.Outline, DetailOutline);
            Add(Box(-0.30f, 0.22f, 0.30f, 0.27f), _palette.MachineIdle, Color.clear, 0f);
            Add(Box(-0.30f, -0.27f, 0.30f, -0.22f), _palette.MachineIdle, Color.clear, 0f);

            Add(Box(-0.44f, -0.42f, -0.30f, 0.42f, 0.04f), body, _palette.Outline, DetailOutline);
            Add(Box(0.30f, -0.42f, 0.44f, 0.42f, 0.04f), body, _palette.Outline, DetailOutline);
        }

        /// <summary>1x2 classic 2-to-2 balancer: 2 input belt stubs on left, 2 output belt stubs on right,
        /// dark 2-lane housing, and a bold cross-balance bar + central diamond hub.</summary>
        private void Splitter()
        {
            Color body = BodyColor(BehaviorKind.Splitter);
            Color channel = Color.Lerp(body, _palette.Outline, 0.35f);
            Color bright = Color.Lerp(_palette.Platform, _palette.MachineIdle, 0.35f);

            // 2 IN stubs on left + 2 OUT stubs on right immediately distinguish Splitter from Cutter.
            BeltStubH(-0.88f, -0.42f, 0.36f, 0.20f);
            BeltStubH(-0.88f, -0.42f, -0.36f, 0.20f);
            BeltStubH(0.42f, 0.88f, 0.36f, 0.20f);
            BeltStubH(0.42f, 0.88f, -0.36f, 0.20f);

            Add(Box(-0.46f, -0.78f, 0.46f, 0.78f, 0.12f), body, _palette.Outline, BodyOutline);
            Add(Box(-0.34f, 0.14f, 0.34f, 0.60f, 0.05f), channel, Color.clear, 0f);
            Add(Box(-0.34f, -0.60f, 0.34f, -0.14f, 0.05f), channel, Color.clear, 0f);
            Add(Box(-0.18f, -0.42f, 0.18f, 0.42f), channel, Color.clear, 0f);

            // Bold vertical balance bar with two-way arrows + bright central diamond hub.
            Add(Box(-0.07f, -0.46f, 0.07f, 0.46f), _palette.Outline, Color.clear, 0f);
            Add(Box(-0.04f, -0.42f, 0.04f, 0.42f), bright, Color.clear, 0f);
            Add(Arrow(0f, 0.46f, 0.14f, 0.20f, 90f), bright, _palette.Outline, 0.015f);
            Add(Arrow(0f, -0.46f, 0.14f, 0.20f, -90f), bright, _palette.Outline, 0.015f);
            Add(ProcMesh.RegularPolygon(4, 0.22f, 0f), _palette.MachineIdle, _palette.Outline, DetailOutline);

            // 2 IN arrows on left stubs + 2 OUT arrows on right stubs.
            Add(Arrow(-0.68f, 0.36f, 0.11f, 0.20f), _palette.BeltArrow, Color.clear, 0f);
            Add(Arrow(-0.68f, -0.36f, 0.11f, 0.20f), _palette.BeltArrow, Color.clear, 0f);
            Add(Arrow(0.68f, 0.36f, 0.11f, 0.20f), _palette.BeltArrow, Color.clear, 0f);
            Add(Arrow(0.68f, -0.36f, 0.11f, 0.20f), _palette.BeltArrow, Color.clear, 0f);
        }

        private void Turret()
        {
            Color body = BodyColor(BehaviorKind.Turret);
            Color mount = _palette.MachineBody;

            // Octagon turret base + dark mechanical inner ring (keeps contrast sharp even with light TurretBody).
            Add(ProcMesh.Rounded(ProcMesh.RegularPolygon(8, 0.56f), 0.08f),
                body, _palette.Outline, BodyOutline);
            Add(ProcMesh.Rounded(ProcMesh.RegularPolygon(8, 0.40f), 0.05f),
                mount, _palette.Outline, DetailOutline);

            // Thick cannon barrel pointing right with a distinct muzzle collar.
            Add(Box(0.14f, -0.14f, 0.86f, 0.14f, 0.03f), mount, _palette.Outline, DetailOutline);
            Add(Box(0.70f, -0.18f, 0.88f, 0.18f, 0.03f), body, _palette.Outline, DetailOutline);

            // Ammo round seated in the chamber.
            Badge(Shape.Full(Quad.Circle), 0.24f, -0.06f, 0f);
        }

        /// <summary>Top-down disposal / shredder pit: rounded dark housing, four bold inward intake arrows,
        /// dark pit with a red hazard rim and prominent red X.</summary>
        private void Sink()
        {
            Add(Box(-0.66f, -0.66f, 0.66f, 0.66f, 0.14f),
                BodyColor(BehaviorKind.Sink), _palette.Outline, BodyOutline);

            // Central dark disposal pit with red hazard rim and bold red shredder X.
            Add(Box(-0.34f, -0.34f, 0.34f, 0.34f, 0.06f), _palette.Outline, _palette.Jam, 0.055f);
            Add(RotatePts(Box(-0.24f, -0.06f, 0.24f, 0.06f), 45f), _palette.Jam, Color.clear, 0f);
            Add(RotatePts(Box(-0.24f, -0.06f, 0.24f, 0.06f), -45f), _palette.Jam, Color.clear, 0f);

            // Four bold inward intake arrows.
            Color arrowColor = Color.Lerp(_palette.Platform, _palette.MachineIdle, 0.35f);
            Add(Arrow(-0.52f, 0f, 0.14f, 0.22f, 0f), arrowColor, _palette.Outline, 0.015f);
            Add(Arrow(0.52f, 0f, 0.14f, 0.22f, 180f), arrowColor, _palette.Outline, 0.015f);
            Add(Arrow(0f, 0.52f, 0.14f, 0.22f, -90f), arrowColor, _palette.Outline, 0.015f);
            Add(Arrow(0f, -0.52f, 0.14f, 0.22f, 90f), arrowColor, _palette.Outline, 0.015f);
        }

        private void BeltStubH(float xMin, float xMax, float cy, float halfH)
        {
            float rail = Mathf.Max(0.05f, halfH * 0.28f);
            Add(Box(xMin, cy - halfH, xMax, cy + halfH, 0.03f), _palette.BeltRail, _palette.Outline, 0.018f);
            Add(Box(xMin + 0.02f, cy - halfH + rail, xMax - 0.02f, cy + halfH - rail), _palette.Belt, Color.clear, 0f);
        }

        private void BeltStubV(float cx, float yMin, float yMax, float halfW)
        {
            float rail = Mathf.Max(0.05f, halfW * 0.28f);
            Add(Box(cx - halfW, yMin, cx + halfW, yMax, 0.03f), _palette.BeltRail, _palette.Outline, 0.018f);
            Add(Box(cx - halfW + rail, yMin + 0.02f, cx + halfW - rail, yMax - 0.02f), _palette.Belt, Color.clear, 0f);
        }

        /// <summary>A crisp V-shaped directional chevron pointing along <paramref name="angleDegrees"/> (0 is east).</summary>
        private static Vector2[] Chevron(float x, float y, float halfWidth, float length, float thickness,
            float angleDegrees = 0f)
        {
            float halfLen = length * 0.5f;
            var pts = new[]
            {
                new Vector2(-halfLen, halfWidth),
                new Vector2(-halfLen + thickness, halfWidth),
                new Vector2(halfLen, 0f),
                new Vector2(-halfLen + thickness, -halfWidth),
                new Vector2(-halfLen, -halfWidth),
                new Vector2(halfLen - thickness, 0f),
            };
            Vector2[] oriented = Mathf.Approximately(angleDegrees, 0f) ? pts : RotatePts(pts, angleDegrees);
            var placed = new Vector2[oriented.Length];
            for (int i = 0; i < oriented.Length; i++)
                placed[i] = oriented[i] + new Vector2(x, y);
            return placed;
        }

        private static Vector2[] RotatePts(Vector2[] pts, float degrees)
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

        /// <summary>A plain inset block: the wall, and the fallback for any behaviour with no figure of its own.</summary>
        private void Block()
        {
            Add(Scaled(ProcMesh.Rounded(ProcMesh.RegularPolygon(4, (0.5f - 0.1f) * 1.4143f, 45f), 0.06f)),
                BodyColor(BehaviorKind.None), _palette.Outline, BodyOutline);
        }

        // ---------------------------------------------------------------- marks

        private Color BodyColor(BehaviorKind behavior) => _palette.BodyColor(behavior);

        /// <summary>Add one opaque polygon, drawn over everything before it.</summary>
        private void Add(Vector2[] points, Color fill, Color line, float width)
        {
            if (points == null || points.Length < 3) return;

            _marks.Add(new Mark(points, fill, line, width));
        }

        /// <summary>The item mark for one shape, at a centre and size, from the same quadrants the map carries.</summary>
        private void Badge(Shape shape, float radius, float x, float y)
        {
            for (int quadrant = 0; quadrant < Shape.QuadrantCount; quadrant++)
            {
                Quad mineral = shape.At(quadrant);
                if (mineral == Quad.Empty) continue;

                IReadOnlyList<Vector2> points = _badges.Points(mineral, quadrant);
                if (points == null || points.Count < 3) continue;

                float k = radius / _badges.Radius;
                var moved = new Vector2[points.Count];
                for (int i = 0; i < points.Count; i++)
                    moved[i] = new Vector2(points[i].x * k + x, points[i].y * k + y);

                Add(moved, _palette.MineralColor(mineral), _palette.Outline, DetailOutline);
            }
        }

        /// <summary>A mark in the machine's own frame, scaled to fit the plate.</summary>
        private Vector2[] Scaled(Vector2[] points)
        {
            if (Mathf.Approximately(_machineScale, 1f)) return points;

            var scaled = new Vector2[points.Length];
            for (int i = 0; i < points.Length; i++) scaled[i] = points[i] * _machineScale;
            return scaled;
        }

        private static Vector2[] RoundedSquare(float half, float corner)
            => ProcMesh.Rounded(ProcMesh.RegularPolygon(4, half * 1.4143f, 45f), corner);

        /// <summary>An axis-aligned rectangle between two corners, rounded by <paramref name="corner"/>.</summary>
        private static Vector2[] Box(float xMin, float yMin, float xMax, float yMax, float corner = 0f)
        {
            float half = Mathf.Min(xMax - xMin, yMax - yMin) * 0.5f;
            if (corner > half) corner = half;

            var points = new[]
            {
                new Vector2(xMin, yMin),
                new Vector2(xMax, yMin),
                new Vector2(xMax, yMax),
                new Vector2(xMin, yMax),
            };

            if (corner <= 0f) return points;

            // Rounded() takes a counter-clockwise polygon and rounds every corner, which this is.
            return ProcMesh.Rounded(points, corner);
        }

        /// <summary>A filled arrowhead pointing along <paramref name="angleDegrees"/> (0 is east).</summary>
        private static Vector2[] Arrow(float x, float y, float halfWidth, float length,
            float angleDegrees = 0f)
        {
            Vector2 Direction(float degrees)
            {
                float a = degrees * Mathf.Deg2Rad;
                return new Vector2(Mathf.Cos(a), Mathf.Sin(a));
            }

            Vector2 forward = Direction(angleDegrees);
            Vector2 right = Direction(angleDegrees + 90f);

            var baseCentre = new Vector2(x, y) - forward * (length * 0.5f);
            var tip = new Vector2(x, y) + forward * (length * 0.5f);

            return new[]
            {
                baseCentre + right * halfWidth,
                tip,
                baseCentre - right * halfWidth,
            };
        }

        /// <summary>A thick arc band, from <paramref name="startDeg"/> to <paramref name="endDeg"/>.</summary>
        private static Vector2[] Arc(float radius, float startDeg, float endDeg, float width)
        {
            const int Segments = 14;
            var points = new Vector2[(Segments + 1) * 2];

            float outer = radius + width * 0.5f;
            float inner = radius - width * 0.5f;

            for (int i = 0; i <= Segments; i++)
            {
                float t = i / (float)Segments;
                float a = Mathf.Lerp(startDeg, endDeg, t) * Mathf.Deg2Rad;
                var direction = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                points[i] = direction * outer;
                points[points.Length - 1 - i] = direction * inner;
            }

            return points;
        }

        // ---------------------------------------------------------------- the rasterising

        private Icon Bake(string name)
        {
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    Color sum = Color.clear;

                    for (int sy = 0; sy < Supersample; sy++)
                    {
                        for (int sx = 0; sx < Supersample; sx++)
                        {
                            var p = new Vector2(
                                ((x + (sx + 0.5f) / Supersample) / Size) * 2f - 1f,
                                ((y + (sy + 0.5f) / Supersample) / Size) * 2f - 1f);
                            sum += Shade(p);
                        }
                    }

                    _pixels[y * Size + x] = sum / (Supersample * Supersample);
                }
            }

            var texture = new Texture2D(Size, Size, TextureFormat.RGBA32, true)
            {
                name = "FACET/BuildIcon/" + name,
                hideFlags = HideFlags.DontSave,
                filterMode = UnityEngine.FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            texture.SetPixels32(_pixels);
            texture.Apply(true);

            return new Icon(texture, new Rect(0f, 0f, 1f, 1f));
        }

        /// <summary>One sample's colour: the last mark containing it wins, and its edge is the outline.</summary>
        private Color Shade(Vector2 p)
        {
            Color colour = Color.clear;

            for (int i = 0; i < _marks.Count; i++)
            {
                Mark mark = _marks[i];
                if (!mark.Contains(p) || !Inside(p, mark.Points)) continue;

                colour = NearEdge(p, mark) ? mark.Line : mark.Fill;
            }

            return colour;
        }

        /// <summary>Even-odd point-in-polygon; every mark here is a simple polygon.</summary>
        private static bool Inside(Vector2 p, Vector2[] points)
        {
            bool inside = false;
            for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
            {
                Vector2 a = points[i], b = points[j];
                if ((a.y > p.y) == (b.y > p.y)) continue;
                if (p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
            }

            return inside;
        }

        private static bool NearEdge(Vector2 p, Mark mark)
        {
            if (mark.Width <= 0f) return false;

            Vector2[] points = mark.Points;
            for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
                if (DistanceToSegment(p, points[j], points[i]) <= mark.Width) return true;

            return false;
        }

        private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float length = ab.sqrMagnitude;
            float t = length <= 0f ? 0f : Mathf.Clamp01(Vector2.Dot(p - a, ab) / length);
            return Vector2.Distance(p, a + ab * t);
        }
    }
}
