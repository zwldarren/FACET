using System;
using System.Collections.Generic;
using Facet.Core;
using UnityEngine;

namespace Facet.Game
{
    /// <summary>
    /// Draws every enemy plus the map's wave entry points as one mesh, rebuilt each frame because
    /// enemies always move. Positions interpolate between the last two ticks with the frame's Alpha, so
    /// a wave walks smoothly at any frame rate.
    ///
    /// Two art rules land here: "colour says which side it is on, the bar above says how damaged it is"
    /// - the body is one fixed hexagon wearing its kind's colour for the whole fight, and the health bar
    /// hanging over it is the only place damage reads - and every enemy wears the round its own group
    /// demands as a quadrant figure in the mineral colours, so what the briefing asked for and what the
    /// walker wants are the same picture.
    ///
    /// The body and weakness figure may each be overridden from the Palette's <see cref="Palette.Visuals"/>:
    /// a body override replaces the hexagonal body for that kind, and the figure follows the same
    /// per-mineral override the belt items use, so the two keep reading as one item.
    ///
    /// It is also a consumer of the simulation's event stream: a kill leaves an expanding ring. Events
    /// come off <see cref="SimWorld.Events"/> - the simulation
    /// says what happened, the view decides what it looks like - so no reaction can change the fight.</summary>
    [DefaultExecutionOrder(112)]
    public sealed class EnemyRenderer : MeshView
    {
        private readonly List<EnemySnapshot> _enemies = new List<EnemySnapshot>();

        private Vector2[] _body;

        // White-4 look: a flat triangle pointing at the core (Tank: bigger, with a dark cut-out).
        private Vector2[] _tri;
        private readonly Vector2[] _triScratch = new Vector2[3];
        private readonly Vector2[] _cutScratch = new Vector2[3];
        private readonly FeedbackEvents _feedback = new FeedbackEvents();
        private float _seconds;
        private float GunDamage => World.Content.IsTurret(BuildKind.Turret)
            ? World.Content.Turret(BuildKind.Turret).Damage : 0f;

        /// <summary>Each kind's override look, resolved once and indexed by (int)EnemyKind.
        /// Disabled overrides use the default hexagonal body.</summary>
        private VisualStyle[] _styles;
        private Vector2[][] _points;

        private ShapeIconSet _weakness;

        /// <summary>Reused per frame: which spawn points the NEXT wave walks in from; sized to the map
        /// at initialization.</summary>
        private bool[] _nextWaveSpawns;

        protected override Palette.Layer Layer => Colors.EnemyLayer;

        /// <summary>A walker is a body standing on the ground, so it drops a shadow. Its health bar and its
        /// weakness figure are readouts drawn in the same mesh, and neither is a thing that stands.</summary>
        protected override bool CastsShadows => true;

        protected override void OnInitialized()
        {
            ReserveFeedbackGeometry(98304);
            _feedback.Reset(World.Events);
            _body = ProcMesh.RegularPolygon(6, Colors.Enemies.BodyRadius, 90f);
            _tri = ProcMesh.RegularPolygon(3, Colors.Enemies.BodyRadius * 1.15f, 0f);
            // One style per kind, not one for the field: the Tank's override must not leak onto the Runner.
            var kinds = (EnemyKind[])Enum.GetValues(typeof(EnemyKind));
            _styles = new VisualStyle[kinds.Length];
            _points = new Vector2[kinds.Length][];
            foreach (EnemyKind kind in kinds)
            {
                _styles[(int)kind] = Colors.Visuals.Enemies.For(kind);
                _points[(int)kind] = VisualShapes.Points(_styles[(int)kind], Colors.CircleSides);
            }

            // Same per-mineral override, radius and outline as the round in a turret's chamber, so the
            // weakness an enemy carries and the round that counters it are one picture (issue #12). The
            // outline is what keeps a gold quarter readable on a red body, and what tells a round quadrant
            // from a square one when the colours are close.
            _weakness = Colors.ShapeIcons(Colors.DemandFigureRadius, Colors.OutlinePixels);

            _nextWaveSpawns = new bool[World.Map.SpawnPoints.Length];
        }

        /// <summary>A new map has its own entry points: the old map's sized markers have to go.</summary>
        protected override void OnWorldRebound()
        {
            _feedback.Reset(World.Events);
            _nextWaveSpawns = new bool[World.Map.SpawnPoints.Length];
        }

        /// <summary>Enemies are always moving, so this view rebuilds every frame.</summary>
        protected override void Observe(in ViewFrame frame)
        {
            _seconds = frame.Seconds;
            _feedback.Capture(World.Events, _seconds,
                (1 << (int)SimEventKind.EnemyDamaged) | (1 << (int)SimEventKind.EnemyKilled),
                Colors.Feedback.Active);
            MarkDirty();
        }

        protected override void AppendFrame(in ViewFrame frame)
        {
            World.Enemies.GetEnemies(_enemies);
            float outlineWidth = OutlineWidth;
            BeginSprites();

            for (int i = 0; i < _enemies.Count; i++)
            {
                EnemySnapshot enemy = _enemies[i];
                Vec2 p = Vec2.Lerp(enemy.PreviousPosition, enemy.Position, frame.Alpha);
                var at = new Vector2(p.X, p.Y);

                // Red outline while it is hurting something - the Core or a machine it stopped to chew;
                // attacking means damage in progress, not damage taken.
                Color outline = enemy.Attacking ? Colors.Jam : Colors.Outline;
                AppendEnemyBody(enemy, at, outline, outlineWidth);

                AppendIcon(_weakness, enemy.Weakness, at, null);
            }

            AppendSpawnMarkers();
            AppendKillBursts();
            AppendImpacts();
            // Draw health bars after all enemy bodies and effects.
            for (int i = 0; i < _enemies.Count; i++)
            {
                EnemySnapshot enemy = _enemies[i];
                Vec2 p = Vec2.Lerp(enemy.PreviousPosition, enemy.Position, frame.Alpha);
                AppendHealthBar(enemy, new Vector2(p.X, p.Y));
            }
            EndSprites();
        }


        private void AppendHealthBar(in EnemySnapshot enemy, Vector2 at)
        {
            Palette.EnemyLook look = Colors.Enemies;
            float pixel = WorldPerPixel;

            float width = Mathf.Max(1f, look.HealthBarWidthPixels) * pixel;
            float height = Mathf.Max(1f, look.HealthBarHeightPixels) * pixel;
            float gap = Mathf.Max(0f, look.HealthBarGapPixels) * pixel;
            float border = Mathf.Clamp(
                look.HealthBarBorderPixels * pixel,
                0f,
                Mathf.Min(width, height) * 0.25f);

            float left = at.x - width * 0.5f;
            float bottom = at.y
                + Mathf.Max(look.BodyRadius, Colors.DemandFigureRadius)
                + OutlineWidth
                + gap;

            // Outer border.
            AppendRect(left, bottom, left + width, bottom + height,
                look.HealthBarBorder);

            float innerLeft = left + border;
            float innerBottom = bottom + border;
            float innerWidth = width - border * 2f;
            float innerHeight = height - border * 2f;

            // Empty track.
            AppendRect(
                innerLeft, innerBottom,
                innerLeft + innerWidth, innerBottom + innerHeight,
                look.HealthBarBackground);

            // Remaining health, filled from left to right.
            float health = Mathf.Clamp01(enemy.HealthFraction);
            if (health > 0f)
            {
                AppendRect(
                    innerLeft, innerBottom,
                    innerLeft + innerWidth * health, innerBottom + innerHeight,
                    look.HealthBarFill);
            }
        }
        private Color HitColour(in EnemySnapshot enemy)
        {
            if (!_feedback.Hit(enemy.Id, out FeedbackEvents.Entry hit)) return Color.clear;
            float age = (_seconds - hit.Seconds) / Mathf.Max(0.01f, Colors.Feedback.HitSeconds);
            if (age < 0f || age >= 1f) return Color.clear;
            int marks = ViewFeedback.DamageMarks(hit.Event.Amount, GunDamage, World.Enemies.ResistedMultiplier);
            Color colour = marks == 2 ? Colors.Feedback.FullHit : Colors.Feedback.HalfHit;
            colour.a = 1f - age;
            return colour;
        }

        private void AppendKillBursts()
        {
            Palette.EnemyLook look = Colors.Enemies;
            for (int i = 0; i < _feedback.Count; i++)
            {
                FeedbackEvents.Entry entry = _feedback[i];
                if (entry.Event.Kind != SimEventKind.EnemyKilled) continue;
                float t = (_seconds - entry.Seconds) / Mathf.Max(0.01f, Colors.Feedback.KillSeconds);
                if (t < 0f || t >= 1f) continue;
                var at = new Vector2(entry.Event.Position.X, entry.Event.Position.Y);
                float radius = Mathf.Lerp(0.12f, look.KillRingRadius, ViewFeedback.EaseOutQuad(t));
                Color colour = look.HitFlash;
                colour.a *= 1f - t;
                AppendFeedbackRing(at, radius, look.KillRingPixels * (1f - t), colour, look.KillRingSegments);
                // Four short spokes distinguish a kill from a hit even in monochrome.
                for (int side = 0; side < 4; side++)
                {
                    Vec2 v = ((Dir)side).ToVec();
                    var d = new Vector2(v.X, v.Y);
                    AppendLane(at + d * radius, at + d * (radius + 0.16f * (1f - t)),
                        WorldPerPixel * Colors.Feedback.StrokePixels * 0.5f, colour);
                }
            }
        }

        private void AppendImpacts()
        {
            Palette.FeedbackLook look = Colors.Feedback;
            float damage = GunDamage;
            for (int i = 0; i < _feedback.Count; i++)
            {
                FeedbackEvents.Entry entry = _feedback[i];
                SimEvent e = entry.Event;
                if (e.Kind != SimEventKind.EnemyDamaged) continue;
                float t = (_seconds - entry.Seconds) / Mathf.Max(0.01f, look.ImpactSeconds);
                if (t < 0f || t >= 1f) continue;
                int marks = ViewFeedback.DamageMarks(e.Amount, damage, World.Enemies.ResistedMultiplier);
                Color colour = marks == 2 ? look.FullHit : look.HalfHit;
                colour.a *= 1f - t;
                var at = new Vector2(e.Position.X, e.Position.Y);
                // Full damage: two rings. Half: one. Unknown amounts: actual number only.
                float radius = Colors.Enemies.BodyRadius + 0.08f + ViewFeedback.EaseOutQuad(t) * 0.14f;
                for (int ring = 0; ring < marks; ring++)
                {
                    float r = radius + ring * 5f * WorldPerPixel;
                    Color edge = Colors.Outline;
                    edge.a *= 1f - t;
                    AppendFeedbackRing(at, r, look.StrokePixels + 2f, edge);
                    AppendFeedbackRing(at, r, look.StrokePixels, colour);
                }
                // Weakness hits pop larger in vivid red with a crisp shadow; resisted hits stay small and muted.
                float rise = ViewFeedback.EaseOutQuad(t);
                if (marks == 2)
                {
                    float pop = Mathf.Lerp(1.22f, 1f, ViewFeedback.EaseOutQuad(Mathf.Clamp01(t * 4f)));
                    float numScale = 1.65f * pop;
                    float alpha = 1f - Mathf.Clamp01((t - 0.35f) / 0.65f);
                    Vector2 numPos = at + new Vector2(0.42f,
                        Colors.DemandFigureRadius + (12f + 20f * rise) * WorldPerPixel);

                    Color shadow = Colors.Outline;
                    shadow.a *= alpha * 0.85f;
                    AppendFeedbackNumber(e.Amount, numPos + new Vector2(1.2f, -1.2f) * WorldPerPixel, shadow, numScale);

                    Color number = new Color(0.92f, 0.14f, 0.12f, alpha);
                    AppendFeedbackNumber(e.Amount, numPos, number, numScale);
                }
                else if (marks == 1)
                {
                    float numScale = 0.72f;
                    Color number = Color.Lerp(Colors.Outline, Colors.Platform, 0.42f);
                    number.a *= 1f - t;
                    Vector2 numPos = at + new Vector2(0.42f,
                        Colors.DemandFigureRadius + (8f + 10f * rise) * WorldPerPixel);
                    AppendFeedbackNumber(e.Amount, numPos, number, numScale);
                }
                else
                {
                    Color number = Colors.Outline;
                    number.a *= 1f - t;
                    Vector2 numPos = at + new Vector2(0.42f,
                        Colors.DemandFigureRadius + (10f + 14f * rise) * WorldPerPixel);
                    AppendFeedbackNumber(e.Amount, numPos, number, 1f);
                }
            }
        }

        /// <summary>The body: a fixed hexagon in the kind's own colour, unless this kind's override
        /// replaces it. A brief hit flash overlays the kind colour; persistent health reads in the bar.</summary>
        private void AppendEnemyBody(in EnemySnapshot enemy, Vector2 at, Color outline, float outlineWidth)
        {
            VisualStyle style = _styles[(int)enemy.Kind];
            Color flash = HitColour(enemy);

            if (style.Override && style.Source == VisualSource.Sprite)
            {
                // A sprite replaces the body's mark, not its footprint: the shipped hexagon is what the
                // walker stands on, so it is what drops the shadow under an authored body.
                AppendShadow(_body, at + style.Offset);
                DrawSprite(style, at, Color.Lerp(Color.white, flash, flash.a));
                return;
            }

            if (style.Override)
            {
                AppendShadow(_points[(int)enemy.Kind], at + style.Offset);
                AppendPolygon(_points[(int)enemy.Kind], at + style.Offset, Color.Lerp(style.Fill, flash, flash.a), style.Outline,
                    OutlineWidthFor(style));
                return;
            }

            // Flat triangle, nose toward the core. No outline unless it is hurting something; the shadow is the
            // palette's shallow down-right copy, which is the whole of its depth.
            Vec2 c = World.Core.Center;
            float angle = Mathf.Atan2(c.Y - at.y, c.X - at.x);
            float cos = Mathf.Cos(angle), sin = Mathf.Sin(angle);
            bool tank = enemy.Kind == EnemyKind.Tank;
            float scale = tank ? 1.35f : 1f;
            for (int i = 0; i < 3; i++)
            {
                Vector2 v = _tri[i] * scale;
                _triScratch[i] = new Vector2(v.x * cos - v.y * sin, v.x * sin + v.y * cos);
            }

            Color body = Color.Lerp(Colors.EnemyColor(enemy.Kind), flash, flash.a);
            AppendShadow(_triScratch, at);
            bool hurting = enemy.Attacking;
            AppendPolygon(_triScratch, at, body, hurting ? outline : body, hurting ? outlineWidth : 0f);

            if (tank)
            {
                for (int i = 0; i < 3; i++)
                {
                    Vector2 v = _tri[i] * (scale * 0.42f);
                    _cutScratch[i] = new Vector2(v.x * cos - v.y * sin, v.x * sin + v.y * cos);
                }
                AppendPolygon(_cutScratch, at, Colors.Outline, Colors.Outline, 0f);
            }
        }

        /// <summary>The wave entry points, each a hollow frame at one alpha this frame: steady and faint
        /// while a wave runs, pulsing with the countdown during an intermission so the map says "something
        /// is coming". The NEXT wave's points also get a solid inner quad, the preview where the player is
        /// already looking.</summary>
        private void AppendSpawnMarkers()
        {
            WaveDirector waves = World.Waves;

            Palette.EnemyLook look = Colors.Enemies;
            float frameAlpha;
            if (waves.Phase == WavePhase.Intermission && waves.IntermissionTotal > 0f)
            {
                // Intermission is the semantic answer ("a countdown is running"); the opening is Held, not
                // counting, so its frames sit steady. The total stays guarded because the fraction divides
                // by it: a 0-second intermission starts its wave the same tick, so there is nothing to pulse.
                float phase = 1f - waves.IntermissionRemaining / waves.IntermissionTotal;
                frameAlpha = look.SpawnPulseCenter + look.SpawnPulseAmplitude * Mathf.Sin(phase * Mathf.PI * 2f * look.SpawnPulseCycles);
            }
            else
            {
                frameAlpha = look.SpawnWaveRunningAlpha;
            }

            for (int i = 0; i < _nextWaveSpawns.Length; i++) _nextWaveSpawns[i] = false;
            WaveDefinition next = waves.NextWaveDefinition;
            if (next != null)
                for (int g = 0; g < next.Groups.Length; g++)
                {
                    // The map resolves a table's door index onto its own entry points, so the lit marker and
                    // the tile enemies enter at are the same answer.
                    int at = World.Map.ResolveSpawn(next.Groups[g].SpawnPoint);
                    if (at >= 0) _nextWaveSpawns[at] = true;
                }

            Color frame = Colors.SpawnMarker;
            frame.a = frameAlpha;

            Color preview = Colors.SpawnMarker;
            preview.a = look.SpawnPreviewAlpha;

            for (int i = 0; i < World.Map.SpawnPoints.Length; i++)
            {
                Int2 cell = World.Map.SpawnPoints[i];

                // A door the map has not opened yet is drawn nowhere: a map may keep a room - and the gate in
                // it - behind the void until a lesson reveals it, and a marker floating in the blank would both
                // give the surprise away and point at ground the wave cannot walk on.
                if (!World.Terrain.KindAt(cell).IsDrawn()) continue;
                float minX = cell.X + look.SpawnFrameInset;
                float minY = cell.Y + look.SpawnFrameInset;
                float maxX = cell.X + 1f - look.SpawnFrameInset;
                float maxY = cell.Y + 1f - look.SpawnFrameInset;
                float thickness = look.SpawnFrameThickness;

                // White-4: the gate is a solid red block with a white chevron pointing in - full strength for
                // the coming wave's gate, the frame's pulse otherwise.
                Color block = Colors.SpawnMarker;
                block.a = _nextWaveSpawns[i] ? 1f : Mathf.Max(0.55f, frameAlpha);
                var door = new Vector2(cell.X + 0.5f, cell.Y + 0.5f);
                Vec2 core = World.Core.Center;
                Vector2 toCore = new Vector2(core.X, core.Y) - door;
                Dir inward = Mathf.Abs(toCore.x) >= Mathf.Abs(toCore.y)
                    ? (toCore.x >= 0f ? Dir.East : Dir.West)
                    : (toCore.y >= 0f ? Dir.North : Dir.South);
                Vec2 in2 = inward.ToVec();
                var into = new Vector2(in2.X, in2.Y);
                var across = new Vector2(-into.y, into.x);

                // Three tiles wide and one deep, in the doorway itself, flush with the map's edge line.
                Vector2 centre = door;
                Vector2 half = new Vector2(Mathf.Abs(into.x) * 0.5f + Mathf.Abs(across.x) * 1.5f,
                    Mathf.Abs(into.y) * 0.5f + Mathf.Abs(across.y) * 1.5f);
                AppendShadowRect(centre.x - half.x, centre.y - half.y, centre.x + half.x, centre.y + half.y);
                AppendRect(centre.x - half.x, centre.y - half.y, centre.x + half.x, centre.y + half.y, block);

                Palette.MachineLook m = Colors.Machines;
                var white = new Color(1f, 1f, 1f, block.a);
                for (int k = -1; k <= 1; k++)
                    AppendChevron(centre + across * k, inward, m.ChevronBack * 1.3f, m.ChevronHalfWidth * 1.6f,
                        m.ChevronLength * 1.6f, white);
            }
        }
    }
}
