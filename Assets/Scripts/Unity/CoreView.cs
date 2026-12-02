using Facet.Core;
using UnityEngine;

namespace Facet.Game
{
    /// <summary>The defended object: one flat block covering its whole <see cref="CoreState.Size"/> x
    /// <see cref="CoreState.Size"/> footprint, with a dark emblem in the middle that tints toward the damage colour as
    /// HP falls - one shape carrying both "this is what you lose on" and "how close you are to losing".
    ///
    /// The emblem is a plate rather than a hole: rounded with the block's own corner, with one light rule inset
    /// inside it. As a hard-cornered flat black square it was the one featureless void on a map of outlined shapes,
    /// and the eye went to it for the wrong reason - the rule is what makes it an inlaid mark, and it is drawn the
    /// way the rest of the map is drawn, at a constant width in pixels so the zoom cannot thin it away.
    ///
    /// The Core is the one view whose rebuild reason is a watched value rather than a revision or the clock: it
    /// redraws when its cell or health changes and while a view-clock hit cue is active. Geometry is built
    /// once in <see cref="OnInitialized"/>.
    ///
    /// A Sprite override replaces the block and emblem with one image, tinted toward the damage colour as the Core
    /// takes hits, so the health readout survives the re-skin.</summary>
    [DefaultExecutionOrder(100)]
    public sealed class CoreView : MeshView
    {
        private readonly FeedbackEvents _feedback = new FeedbackEvents(16);
        private float _seconds;
        private bool _feedbackWasActive;
        private bool _wasAnimating;
        private Vector2[] _block;
        private Vector2[] _emblem;

        /// <summary>The emblem's rule: the same square inset by the palette's distance, its outline grown outward to
        /// a constant width in pixels - so the plate is marked the way the map is drawn, and not with a second
        /// outline.</summary>
        private Vector2[] _rule;

        private VisualStyle _core;

        private Int2 _seenCell = new Int2(int.MinValue, int.MinValue);
        private float _seenFraction = -1f;

        protected override Palette.Layer Layer => Colors.CoreLayer;

        /// <summary>The Core is the largest solid thing on the map, and the one the eye has to find: it
        /// drops a shadow like every other body.</summary>
        protected override bool CastsShadows => true;

        protected override void OnInitialized()
        {
            _feedback.Reset(World.Events);
            _core = Colors.Visuals.Core;

            // Counter-clockwise, which ProcMesh requires of every polygon.
            float size = CoreState.Size;
            float inset = Colors.CoreBlock.Inset;
            _block = ProcMesh.Rounded(new[]
            {
                new Vector2(inset, inset),
                new Vector2(size - inset, inset),
                new Vector2(size - inset, size - inset),
                new Vector2(inset, size - inset),
            }, Colors.CoreBlock.CornerRadius);

            float emblemTiles = Colors.CoreBlock.EmblemTiles;
            float min = size * 0.5f - emblemTiles * 0.5f;
            float max = size * 0.5f + emblemTiles * 0.5f;

            // The emblem is cut with the block's own rounding: a hard square inside a rounded slab read as a hole
            // in the paper rather than a mark on it, and the rounding is the only thing the two have to agree on.
            // Its radius is capped against its own side, so a larger emblem cannot round itself into a disc.
            float emblemRadius = Mathf.Clamp(Colors.CoreBlock.EmblemRadius, 0f, emblemTiles * 0.2f);
            _emblem = ProcMesh.Rounded(new[]
            {
                new Vector2(min, min),
                new Vector2(max, min),
                new Vector2(max, max),
                new Vector2(min, max),
            }, emblemRadius);

            // The rule, as the emblem's own square inset and rounded a little tighter: concentric with the plate, so
            // the mark reads as one object with a frame in it rather than as two shapes stacked.
            float ruleInset = Mathf.Clamp(Colors.CoreBlock.EmblemRuleInset, 0f, emblemTiles * 0.4f);
            _rule = ProcMesh.Rounded(new[]
            {
                new Vector2(min + ruleInset, min + ruleInset),
                new Vector2(max - ruleInset, min + ruleInset),
                new Vector2(max - ruleInset, max - ruleInset),
                new Vector2(min + ruleInset, max - ruleInset),
            }, Mathf.Max(0f, emblemRadius - ruleInset * 0.5f));
        }

        protected override void Observe(in ViewFrame frame)
        {
            _seconds = frame.Seconds;
            if (_feedbackWasActive != Colors.Feedback.Active) MarkDirty();
            _feedbackWasActive = Colors.Feedback.Active;
            _feedback.Capture(World.Events, _seconds, 1 << (int)SimEventKind.CoreDamaged, Colors.Feedback.Active);
            // Keep rebuilding through the final clean frame so an expired/disabled flash cannot stick.
            CoreState core = World.Core;
            float age = ImpactAge();
            bool needsIncome = World.Status == GameStatus.Playing
                && !CoreSinkSystem.HasInboundBelt(World.TileGrid, World.Belts, core.Cell);
            bool animating = (age >= 0f && age < 1f) || needsIncome;
            if (animating || _wasAnimating) MarkDirty();
            _wasAnimating = animating;
            if (core.Cell == _seenCell && Mathf.Abs(core.HealthFraction - _seenFraction) < 0.001f) return;

            _seenCell = core.Cell;
            _seenFraction = core.HealthFraction;
            MarkDirty();
        }

        protected override void OnWorldRebound()
        {
            _feedback.Reset(World.Events);
            _wasAnimating = false;
            _seenCell = new Int2(int.MinValue, int.MinValue);
            _seenFraction = -1f;
            MarkDirty();
        }

        protected override void AppendFrame(in ViewFrame frame)
        {
            CoreState core = World.Core;
            var origin = new Vector2(core.Cell.X, core.Cell.Y);
            BeginSprites();

            if (_core.Override && _core.Source == VisualSource.Sprite)
            {
                var centre = new Vector2(core.Cell.X + CoreState.Size * 0.5f, core.Cell.Y + CoreState.Size * 0.5f);
                Color tint = Color.Lerp(Colors.CoreDamage, Color.white, core.HealthFraction);
                // A sprite replaces the block's mark, not its footprint: the shipped block is what stands
                // on the ground, so it is what drops the shadow under an authored body.
                AppendShadow(_block, origin + _core.Offset);
                DrawSprite(_core, centre, FlashTint(tint));
                AppendIntakeCue(core.Cell, origin);
                AppendCoreImpact(origin);
                EndSprites();
                return;
            }

            // A procedural override may recolour the block's healthy end and outline; the health tint and emblem stay
            // the palette's, so the damage readout is never lost.
            Color healthy = _core.Override ? _core.Fill : Colors.Core;
            Color outline = _core.Override ? _core.Outline : Colors.Outline;
            float outlineWidth = _core.Override ? OutlineWidthFor(_core) : OutlineWidth;

            Color fill = Color.Lerp(Colors.CoreDamage, healthy, core.HealthFraction);
            Color emblem = Color.Lerp(Colors.CoreDamage, Colors.Outline, core.HealthFraction);

            AppendShadow(_block, origin);
            AppendPolygon(_block, origin, FlashTint(fill), outline, outlineWidth);

            // No outline of its own: it sits inside the block, where a second outline would read as a seam. The rule
            // inside it is a band of the block's own colour lifted off the ink, drawn the way an outline is drawn -
            // grown outward from a polygon, at a constant width in pixels - so it holds its weight at every zoom.
            AppendPolygon(_emblem, origin, emblem, emblem, 0f);

            float width = Mathf.Clamp(Colors.CoreBlock.EmblemRulePixels, 0f, 8f) * WorldPerPixel;
            if (width > 0f)
                AppendPolygonOutline(_rule, origin,
                    Color.Lerp(emblem, healthy, Mathf.Clamp(Colors.CoreBlock.EmblemRuleLight, 0f, 1f)), width);

            AppendIntakeCue(core.Cell, origin);
            AppendCoreImpact(origin);
            EndSprites();
        }

        /// <summary>When no belt feeds the Core yet, pulse inward intake arrows along its open edges so the
        /// player never forgets to route an ore belt home for income. Disappears the moment any belt points in.</summary>
        private void AppendIntakeCue(Int2 coreCell, Vector2 origin)
        {
            if (World.Status != GameStatus.Playing) return;
            if (CoreSinkSystem.HasInboundBelt(World.TileGrid, World.Belts, coreCell)) return;

            float pulse = 0.5f + 0.5f * Mathf.Sin(_seconds * 4.2f);
            Color arrow = Color.Lerp(Colors.HudAccent, Colors.BeltBlocked, pulse * 0.45f);
            arrow.a = Mathf.Lerp(0.45f, 0.95f, pulse);
            float nudge = (pulse - 0.5f) * 0.07f;

            Palette.MachineLook look = Colors.Machines;
            float back = look.ChevronBack * 1.05f;
            float halfW = look.ChevronHalfWidth * 1.25f;
            float len = look.ChevronLength * 1.25f;
            float size = CoreState.Size;

            // North edge (arrows point South into Core)
            if (SideOpen(coreCell, 0, CoreState.Size, horizontal: true))
            {
                AppendChevron(new Vector2(origin.x + 1.25f, origin.y + size - 0.28f - nudge), Dir.South, back, halfW, len, arrow);
                AppendChevron(new Vector2(origin.x + size - 1.25f, origin.y + size - 0.28f - nudge), Dir.South, back, halfW, len, arrow);
            }
            // South edge (arrows point North into Core)
            if (SideOpen(coreCell, 0, -1, horizontal: true))
            {
                AppendChevron(new Vector2(origin.x + 1.25f, origin.y + 0.28f + nudge), Dir.North, back, halfW, len, arrow);
                AppendChevron(new Vector2(origin.x + size - 1.25f, origin.y + 0.28f + nudge), Dir.North, back, halfW, len, arrow);
            }
            // West edge (arrows point East into Core)
            if (SideOpen(coreCell, -1, 0, horizontal: false))
            {
                AppendChevron(new Vector2(origin.x + 0.28f + nudge, origin.y + 1.25f), Dir.East, back, halfW, len, arrow);
                AppendChevron(new Vector2(origin.x + 0.28f + nudge, origin.y + size - 1.25f), Dir.East, back, halfW, len, arrow);
            }
            // East edge (arrows point West into Core)
            if (SideOpen(coreCell, CoreState.Size, 0, horizontal: false))
            {
                AppendChevron(new Vector2(origin.x + size - 0.28f - nudge, origin.y + 1.25f), Dir.West, back, halfW, len, arrow);
                AppendChevron(new Vector2(origin.x + size - 0.28f - nudge, origin.y + size - 1.25f), Dir.West, back, halfW, len, arrow);
            }
        }

        private bool SideOpen(Int2 coreCell, int offsetX, int offsetY, bool horizontal)
        {
            for (int i = 0; i < CoreState.Size; i++)
            {
                Int2 cell = horizontal
                    ? new Int2(coreCell.X + i, coreCell.Y + offsetY)
                    : new Int2(coreCell.X + offsetX, coreCell.Y + i);
                if (!World.Terrain.KindAt(cell).IsObstacle())
                    return true;
            }
            return false;
        }

        private float ImpactAge()
        {
            if (_feedback.Count == 0) return 1f;
            return (_seconds - _feedback[0].Seconds) / Mathf.Max(0.01f, Colors.Feedback.CoreHitSeconds);
        }

        private Color FlashTint(Color body)
        {
            float t = ImpactAge();
            return t >= 0f && t < 1f ? Color.Lerp(body, Colors.Feedback.CoreHit, (1f - t) * 0.8f) : body;
        }

        private void AppendCoreImpact(Vector2 origin)
        {
            float t = ImpactAge();
            if (t < 0f || t >= 1f) return;
            Color colour = Colors.Feedback.CoreHit;
            colour.a *= 1f - t;
            float extra = 0.08f + ViewFeedback.EaseOutQuad(t) * 0.25f;
            float loX = origin.x - extra, loY = origin.y - extra;
            float hiX = origin.x + CoreState.Size + extra, hiY = origin.y + CoreState.Size + extra;
            float w = Mathf.Min(CoreState.Size * 0.2f, Mathf.Max(1f, Colors.Feedback.StrokePixels) * WorldPerPixel);
            AppendRect(loX, loY, hiX, loY + w, colour);
            AppendRect(loX, hiY - w, hiX, hiY, colour);
            AppendRect(loX, loY + w, loX + w, hiY - w, colour);
            AppendRect(hiX - w, loY + w, hiX, hiY - w, colour);
        }
    }
}
