using System;
using Facet.Core;
using UnityEngine;

namespace Facet.Game
{
    /// <summary>Draws the map's ground and its tile grid as one mesh of thin quads: every tile the map calls
    /// ground filled with <see cref="Palette.Platform"/>, then the lines on top - what separates the buildable
    /// world from the void the camera sits in.
    ///
    /// <b>The ground is drawn per tile, not as one rectangle.</b> A map may leave tiles out (the void kind), and
    /// those are not ground, so nothing is drawn there and the background shows through. What is filled is runs of
    /// adjacent ground within a row, and what is lined is only boundaries that touch ground, so a hole in the map
    /// stays a hole. A plain map comes out of the same loop as one run per row. The grid rebuilds only when the
    /// zoom moves the screen-pixel size, the rebuild reason the gate owns: the line width is a screen-space
    /// constant, and without it the lines fade into sub-pixel aliasing at the camera's far end.</summary>
    [DefaultExecutionOrder(100)]
    public sealed class GridRenderer : MeshView
    {
        /// <summary>Floor for the line's half-width, so a degenerate quad can never reach the mesh.</summary>
        private const float MinHalfWidth = 0.0005f;

        private TileGrid _grid;
        private TerrainField _terrain;

        protected override Palette.Layer Layer => Colors.GridLayer;

        protected override void OnInitialized()
        {
            _grid = World.TileGrid;
            _terrain = World.Terrain;
        }

        /// <summary>The ground follows the map, and so do its lines.</summary>
        protected override void OnWorldRebound()
        {
            _grid = World.TileGrid;
            _terrain = World.Terrain;
        }

        /// <summary>The version the current mesh was built from. A lesson's reveal opens ground mid-run, which
        /// is the one thing that moves the shape the grid draws; a restart re-stamps it.</summary>
        private int _seenVersion = -1;

        protected override void Observe(in ViewFrame frame)
        {
            int version = World.Terrain.Version;
            if (version == _seenVersion) return;

            _seenVersion = version;
            MarkDirty();
        }

        protected override void AppendFrame(in ViewFrame frame)
        {
            float half = Mathf.Max(Colors.GridLinePixels * frame.WorldPerPixel * 0.5f, MinHalfWidth);

            // White-4: one sheet of paper under the whole map and its margin, so the outside is white too.
            AppendRect(-Margin, -Margin, _grid.Width + Margin, _grid.Height + Margin, Colors.Platform);
            AppendGround();

            // Every boundary with ground on at least one side gets a line; ground on both sides is an ordinary grid
            // line. Runs of live boundaries are merged, so a plain map draws the same W+1 and H+1 lines at the same cost.
            for (int x = 0; x <= _grid.Width; x++)
            {
                AppendRuns(alongY: true, y => LiveColumnBoundary(x, y),
                    (start, end) => AppendRect(x - half, start, x + half, end, Colors.GridLine));
            }

            for (int y = 0; y <= _grid.Height; y++)
            {
                AppendRuns(alongY: false, x => LiveRowBoundary(x, y),
                    (start, end) => AppendRect(start, y - half, end, y + half, Colors.GridLine));
            }

            AppendOutsideGrid(half);
            AppendFrameMarks(frame.WorldPerPixel);
        }

        /// <summary>White-4: how far the paper runs past the map on every side, in tiles.</summary>
        private const int Margin = 48;

        /// <summary>White-4: the grid carries on past the map's edge, over the same light paper, so the map reads as
        /// a drawing on a sheet. Every boundary the map's own pass did not draw is drawn here, merged into runs.</summary>
        private void AppendOutsideGrid(float half)
        {
            int minX = -Margin, maxX = _grid.Width + Margin, minY = -Margin, maxY = _grid.Height + Margin;
            for (int x = minX; x <= maxX; x++)
            {
                int y = minY;
                while (y < maxY)
                {
                    if (LiveColumnBoundary(x, y)) { y++; continue; }
                    int start = y;
                    while (y < maxY && !LiveColumnBoundary(x, y)) y++;
                    AppendRect(x - half, start, x + half, y, Colors.GridLine);
                }
            }

            for (int y = minY; y <= maxY; y++)
            {
                int x = minX;
                while (x < maxX)
                {
                    if (LiveRowBoundary(x, y)) { x++; continue; }
                    int start = x;
                    while (x < maxX && !LiveRowBoundary(x, y)) x++;
                    AppendRect(start, y - half, x, y + half, Colors.GridLine);
                }
            }
        }

        /// <summary>White-4: the sketch's registration marks - an L at each corner of the map's drawn extent, one
        /// tile out, and a small cross every few tiles along the four sides between them.</summary>
        private void AppendFrameMarks(float pixel)
        {
            int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
            for (int y = 0; y < _grid.Height; y++)
                for (int x = 0; x < _grid.Width; x++)
                {
                    if (!Drawn(new Int2(x, y))) continue;
                    if (x < x0) x0 = x;
                    if (y < y0) y0 = y;
                    if (x + 1 > x1) x1 = x + 1;
                    if (y + 1 > y1) y1 = y + 1;
                }
            if (x0 == int.MaxValue) return;

            // On the edge line: the outer wall is one tile thick, and the line runs along its inner side.
            float left = x0 + 1f, bottom = y0 + 1f, right = x1 - 1f, top = y1 - 1f;
            float t = Mathf.Max(1.5f * pixel, MinHalfWidth);
            const float arm = 1.2f, cross = 0.25f, step = 6f;
            Color ink = Colors.Outline;

            // Corners.
            AppendRect(left - t, bottom - t, left + arm, bottom + t, ink);
            AppendRect(left - t, bottom - t, left + t, bottom + arm, ink);
            AppendRect(right - arm, bottom - t, right + t, bottom + t, ink);
            AppendRect(right - t, bottom - t, right + t, bottom + arm, ink);
            AppendRect(left - t, top - t, left + arm, top + t, ink);
            AppendRect(left - t, top - arm, left + t, top + t, ink);
            AppendRect(right - arm, top - t, right + t, top + t, ink);
            AppendRect(right - t, top - arm, right + t, top + t, ink);


        }

        private void Cross(float x, float y, float r, float t, Color ink)
        {
            AppendRect(x - r, y - t, x + r, y + t, ink);
            AppendRect(x - t, y - r, x + t, y + r, ink);
        }

        /// <summary>Fill every run of adjacent ground in a row: one quad per run, so a plain map is one quad per row
        /// and an irregular one as many as it has spans.</summary>
        private void AppendGround()
        {
            for (int y = 0; y < _grid.Height; y++)
            {
                AppendRuns(alongY: false, x => Drawn(new Int2(x, y)),
                    (start, end) => AppendRect(start, y, end, y + 1, Colors.Platform));
            }
        }

        /// <summary>Walk one line of cells merging consecutive live cells into a run and emitting one quad per run.
        /// The merge rule lives here so a run is defined once: scanning starts at 0, skips dead cells, and extends a
        /// run while the next cell is live, so the run boundaries and their order match the old inline loops. The
        /// caller's <paramref name="live"/> predicate closes over the line's fixed coordinate;
        /// <paramref name="alongY"/> picks the walk direction - a column when true (length the grid's height), a row
        /// when false (length its width).</summary>
        private void AppendRuns(bool alongY, Func<int, bool> live, Action<int, int> emit)
        {
            int count = alongY ? _grid.Height : _grid.Width;
            int p = 0;
            while (p < count)
            {
                if (!live(p)) { p++; continue; }

                int start = p;
                while (p < count && live(p)) p++;
                emit(start, p);
            }
        }

        /// <summary>Is the ground at this tile drawn at all? The void is the one kind that is not.</summary>
        private bool Drawn(Int2 cell)
            => _grid.InBounds(cell) && _terrain.KindAt(cell).IsDrawn();

        /// <summary>Does the vertical boundary at x, on row y, touch any ground? Off the map is not ground, so the
        /// map's own edge is lined.</summary>
        private bool LiveColumnBoundary(int x, int y)
            => Drawn(new Int2(x - 1, y)) || Drawn(new Int2(x, y));

        /// <summary>Does the horizontal boundary at y, on column x, touch any ground?</summary>
        private bool LiveRowBoundary(int x, int y)
            => Drawn(new Int2(x, y - 1)) || Drawn(new Int2(x, y));
    }
}
