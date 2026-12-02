using System;
using System.Collections.Generic;

namespace Facet.Core
{
    /// <summary>
    /// The whole logic layer. Deterministic, engine-free, advanced exactly once per fixed tick by the
    /// host; nothing here knows about Unity, DeltaTime or frame rates.
    ///
    /// The tick order is the design's causal order - each step exists because the next needs its
    /// result: build commands, belts, machines, core sink, projectiles, path field, enemies, waves.
    ///
    /// <see cref="Events"/> is filled alongside all eight and never read back - it is derived, so the
    /// stream cannot change what a tick does, and reactions happen through it instead of by polling
    /// for edges.
    ///
    /// The seam: <b>the fields are the interface to the modules; the methods are only for what has no
    /// field to cross to.</b> Module verbs live on the module
    /// (<c>world.Belts.TrySpawnItem(...)</c>, <c>world.Waves.StartNextWave()</c>); what stays here
    /// forwards to deliberately private state (<see cref="_build"/>, <see cref="_machineSystem"/>)
    /// or lands on a tick boundary on the world's own clock (<see cref="RequestNextWave"/>,
    /// <see cref="RequestRestart"/>).
    /// </summary>
    public sealed class SimWorld
    {
        public readonly TileGrid TileGrid;
        public readonly TerrainField Terrain;
        public readonly BeltField Belts;
        public readonly MachineField Machines;
        public readonly EnemyField Enemies;
        public readonly ProjectileField Projectiles;
        public readonly WaveDirector Waves;
        public readonly SimConfig Config;
        public readonly EconomyState Economy;

        /// <summary>The lesson this map teaches and how far the player has got through it. Always present - a
        /// map without a script has an inactive one - so every reader can ask it a question without a null
        /// check, and the two things it gates (which buildings exist, and when a wave is allowed) are asked
        /// through <see cref="IsUnlocked"/> and <see cref="Waves"/> rather than of it directly.</summary>
        public readonly TutorialState Tutorial;

        /// <summary>What this run has researched and what is on offer. Always present - a map without a schedule
        /// has an inactive one that allows everything - so the bar and the build rule ask it without a null check.
        /// </summary>
        public readonly ResearchState Research;

        /// <summary>The content this run reads: every cost, machine stat, gun number and enemy profile.
        /// Injected rather than read from a static, so a test or a replay can run a different table and
        /// stay reproducible.</summary>
        public readonly ContentDatabase Content;

        /// <summary>
        /// What the simulation reported doing this run: built, removed, jammed, banked, shot, killed,
        /// damaged, and the wave and run endings. Filled by the tick, read by any reactor.
        ///
        /// <b>The simulation appends; the reader clears.</b> See <see cref="SimEventBuffer"/> for why
        /// that is the reader's job, not the tick's.
        /// </summary>
        public readonly SimEventBuffer Events = new SimEventBuffer();

        /// <summary>The map this run is played on. Fixed for the world's lifetime.</summary>
        public MapDefinition Map { get; }

        /// <summary>Ticks elapsed since the run started. The clock everything else reads.</summary>
        public int TickCount { get; private set; }

        /// <summary>Paused worlds do not advance and do not accept build commands.</summary>
        public bool Paused;

        /// <summary>Playing until the Core falls or the last wave is cleared.</summary>
        public GameStatus Status { get; private set; }

        /// <summary>The defended object, and the bank. Losing it loses the run.</summary>
        public CoreState Core;

        /// <summary>The building the player has selected, or null for the inspect cursor: nothing
        /// selected, so the left button reads the map instead of building on it.</summary>
        public BuildKind? SelectedKind => _build.Selected;

        /// <summary>The building the player last read - the tile the HUD's info card describes while
        /// nothing is selected. Out of bounds when nothing is pinned.</summary>
        public Int2 InspectedCell => _build.InspectedCell;

        /// <summary>Is there something at this cell worth reading? The cursor, the click and the info
        /// card all read this one answer.</summary>
        public bool CanInspect(Int2 cell) => _build.CanInspect(cell);

        /// <summary>Which way the ghost under the cursor faces, so the view can draw the same facing the
        /// simulation would use: the run's own direction while a belt is being dragged, the placement
        /// ghost's otherwise.</summary>
        public Dir PlacementDirection => _build.PlacementDirection;

        private readonly MachineSystem _machineSystem;
        private readonly CoreSinkSystem _sink;

        /// <summary>Belts laid on ore mine it directly.</summary>
        private readonly BeltMining _mining;

        /// <summary>How many lines each belt carries, re-read before the belts move whenever the layout has
        /// changed - so a run out of a merge runs fast enough to take both of the lines feeding it.</summary>
        private readonly BeltFlow _flow;

        private readonly BuildController _build;

        /// <summary>The walkers' way to the Core, rebuilt in the tick whenever the machines' solidity
        /// changed (a placement, a removal, a building destroyed by enemies, a restart).</summary>
        private readonly PathField _paths;

        /// <summary>A start-wave request that has not been applied yet. Set between ticks, consumed
        /// by <see cref="Tick"/>.</summary>
        private bool _waveRequested;

        /// <summary>A restart request from the HUD's button, applied on the next tick so a click lands
        /// on a tick boundary like every other input instead of mutating the run mid-frame.</summary>
        private bool _restartRequested;

        /// <summary>A wave-retry request from the loss screen, keeping the factory layout intact.</summary>
        private bool _retryWaveRequested;

        private int _reachTick = -1;
        private readonly List<Int2> _reachRoute = new List<Int2>();
        private readonly List<Int2> _reachScratch = new List<Int2>();

        public SimWorld(MapDefinition map, SimConfig config, ContentDatabase content = null)
        {
            Map = map ?? throw new ArgumentNullException(nameof(map));
            Config = config ?? throw new ArgumentNullException(nameof(config));
            Content = content ?? ContentDatabase.Default;

            TileGrid = new TileGrid(map.Width, map.Height);
            Terrain = new TerrainField(TileGrid);
            Belts = new BeltField(TileGrid, Terrain, Events);
            Machines = new MachineField(TileGrid, Terrain, Belts, Content, Events, Map);
            _paths = new PathField(TileGrid, Terrain, Machines, Content);
            Enemies = new EnemyField(Content, Events, TileGrid, Terrain, Machines, _paths);
            Enemies.ResistedMultiplier = map.MismatchDamage;
            Projectiles = new ProjectileField();
            Waves = new WaveDirector(Enemies, map, Events, Config.FreshSeed);
            Economy = new EconomyState(Content, map.StartShapes);
            Tutorial = new TutorialState(map.Tutorial, Machines, Belts, Economy, Waves, content: Content);
            Research = new ResearchState(map.Research, Economy, (script, research) =>
                new TutorialState(script, Machines, Belts, Economy, Waves, research, Content));

            _machineSystem = new MachineSystem(TileGrid, Terrain, Belts, Machines, Enemies, Projectiles,
                Content, Events);
            _sink = new CoreSinkSystem(TileGrid, Belts, Economy, Events);
            _mining = new BeltMining(TileGrid, Terrain, Belts, Content);
            _flow = new BeltFlow(TileGrid, Belts, Machines, Content);
            _build = new BuildController(TileGrid, Terrain, map, Belts, Machines, Economy, Content, Events,
                Tutorial, Research);

            // The Core first, then the ground: a map's terrain may not bury the thing the player
            // defends, so the Core's tiles are already claimed by the time the ground is stamped.
            PlaceCore(Map.CoreCell);
            Terrain.Stamp(map);
            StandPrebuilt();
            Status = GameStatus.Playing;

            // The clock's gate has to agree with the lesson from the first frame, not from the first tick: the
            // HUD reads "is there a wave to start" between them.
            Waves.HoldEveryWait = Tutorial.GatesWaves;
        }

        /// <summary>Advance one fixed step. Call at exactly SimConfig.TickRate Hz.</summary>
        public void Tick(InputCommand cmd)
        {
            // Stamp the stream before anything can report: every event this tick carries this tick's
            // number, which is what lets a reader place it in time after several catch-up ticks.
            Events.Tick = TickCount;

            // Restart is honoured even while paused or after the run ended: it is the only way back.
            // The HUD's button goes through RequestRestart, for the same reason the start-wave button
            // goes through RequestNextWave - a click happens between ticks and this world knows the order.
            if (cmd.RestartPressed || _restartRequested)
            {
                _restartRequested = false;
                Restart();
                return;
            }

            if (_retryWaveRequested)
            {
                _retryWaveRequested = false;
                if (RetryWave()) return;
            }

            if (Paused || Status != GameStatus.Playing)
            {
                // A request that arrives while the world is stopped is dropped, not queued: pausing
                // and clicking the button in the same breath must not start a wave on resume.
                _waveRequested = false;

                // Selection, the inspect pin, the ghost's facing and the sorter's filter are not world
                // changes - the HUD's build bar keeps responding while the run is held, and a paused
                // player can read their own base and re-aim a line. They come through the same command
                // as a number key.
                _build.ApplySelection(cmd);

                // A paused player clicking "NEXT" on an explanation popup must never see a dead button:
                // advancing an Acknowledge line changes no physics or wave state.
                if (Status == GameStatus.Playing && _tutorialNextRequested)
                {
                    _tutorialNextRequested = false;
                    if (Tutorial.CanAcknowledge)
                    {
                        Tutorial.Acknowledge();
                        int linesBeforePause = Tutorial.StepsCompleted;
                        Tutorial.Step();
                        if (Tutorial.StepsCompleted > linesBeforePause)
                            LayLessonGround(linesBeforePause, Tutorial.StepsCompleted);
                        Waves.HoldEveryWait = Tutorial.GatesWaves;
                    }
                    if (Research.Lesson != null && Research.Lesson.CanAcknowledge)
                    {
                        Research.Acknowledge();
                        Research.Step(Waves.Cleared, Waves.Phase == WavePhase.Running);
                    }
                    Waves.HoldCountdown = Research.Teaching || Tutorial.HoldsClockCountdown;
                }
                return;
            }

            _build.Apply(cmd);

            // The opening countdown starts on the tick the player's first building lands, so planning
            // costs nothing and building costs time. Said every tick once they have built - the clock
            // decides that only the first one means anything. A run whose waits belong to its tutorial is not
            // armed this way at all (<see cref="WaveDirector.HoldEveryWait"/>); the lesson releases them.
            if (_build.HasBuilt) Waves.ArmFirstWave();

            _flow.Update();
            Belts.Step(SimConfig.TickDt, Config.BeltSpeed);
            _machineSystem.Step(SimConfig.TickDt);
            _mining.Step(SimConfig.TickDt);
            _sink.Step(Core.Cell);
            Projectiles.Step(SimConfig.TickDt, Enemies);
            _paths.Sync();
            Enemies.Step(SimConfig.TickDt, ref Core);

            // The lesson reads the tick that just finished - a shape really banked, a round
            // in a chamber, a half off a cutter - and releases the wave it is waiting on there and then, before
            // the clock step gets to look at the gate. Read after the machines, because the question "is that
            // turret loaded" is the machine system's answer and not the previous tick's.
            // The coached lesson's inputs, handed over before it reads the tick: what the player is holding,
            // whether the popup's button was pressed, and whether a wave was asked for - N and the button both
            // land here, so the line that asks for the wave sees the press that answers it.
            Tutorial.NoteSelection(_build.Selected);
            Research.NoteSelection(_build.Selected);
            if (_tutorialNextRequested)
            {
                _tutorialNextRequested = false;
                Tutorial.Acknowledge();
                Research.Acknowledge();
            }
            if (cmd.StartWavePressed || _waveRequested) Tutorial.NoteWaveCall();

            int linesBefore = Tutorial.StepsCompleted;
            Tutorial.Step();
            if (Tutorial.StepsCompleted > linesBefore) LayLessonGround(linesBefore, Tutorial.StepsCompleted);

            // The gate is said here and only here - after the lesson has had its say and before the clock can
            // open a wait - so a line ticked on the same tick a wave is cleared cannot leave the run holding a
            // wait nobody is left to release. Between this tick's opening and here the field still carries last
            // tick's answer, which is the same answer: the lesson only ever changes inside the step above.
            Waves.HoldEveryWait = Tutorial.GatesWaves;

            // A research lesson or an active setup/read tutorial line stops the countdown, so the wave it
            // prepares for waits for the player to finish reading or wiring their first line.
            Waves.HoldCountdown = Research.Teaching || Tutorial.HoldsClockCountdown;
            Waves.Step(SimConfig.TickDt);

            // Research is offered on the tick a wave is cleared - read after the wave step that clears it - and
            // bought on the tick the player asks, after the offer, so a request made the frame a key appears lands.
            Research.Step(Waves.Cleared, Waves.Phase == WavePhase.Running);
            if (_researchRequested.HasValue)
            {
                Research.TryResearch(_researchRequested.Value);
                _researchRequested = null;
            }

            // The N key and the HUD's button, applied *after* the wave step: step 8 ends a wave on the
            // tick its last enemy dies, so a request in that same tick would find a wave still running
            // and be swallowed. Here it starts the intermission step 8 just opened; a running wave or a
            // finished run ignores it, so this stays "start it now, only once".
            if (cmd.StartWavePressed || _waveRequested)
            {
                _waveRequested = false;
                Waves.StartNextWave();
            }

            if (!Core.Alive)
            {
                Status = GameStatus.Lost;
                Events.RunEnded(won: false);
            }
            else if (Waves.Finished)
            {
                Status = GameStatus.Won;
                Events.RunEnded(won: true);
            }

            TickCount++;
        }

        /// <summary>Wipe the run and rebuild it from the map's own data, keeping this object alive so
        /// every view that holds a reference to the world keeps working.</summary>
        public void Restart()
        {
            TileGrid.Clear();
            Terrain.Clear();

            Machines.Clear();
            Belts.Clear();
            Enemies.Clear();
            Projectiles.Clear();

            PlaceCore(Map.CoreCell);
            Terrain.Stamp(Map);

            Waves.Reset();
            Tutorial.Reset();
            _tutorialNextRequested = false;
            _machineSystem.Reset();
            _mining.Reset();
            _build.Reset();
            Economy.Reset(Map.StartShapes);
            Research.Reset();
            Waves.HoldCountdown = false;
            _researchRequested = null;
            StandPrebuilt();

            Paused = false;
            Status = GameStatus.Playing;
            _reachTick = -1;
            TickCount = 0;
            _waveRequested = false;
            _restartRequested = false;
            _retryWaveRequested = false;
            Events.Tick = 0;
            Events.Clear();

            // A restart is a new run, so the lesson starts over and holds the clock again from the first
            // frame rather than from the first tick.
            Waves.HoldEveryWait = Tutorial.GatesWaves;
        }

        /// <summary>Ask for the next wave on the next tick. The HUD's button calls this because a click
        /// happens between ticks and only this world knows the tick order. A test that means to start a
        /// wave writes <c>world.Waves.StartNextWave()</c> on the clock directly.</summary>
        public void RequestNextWave() => _waveRequested = true;

        /// <summary>The coached popup's button (or Enter): "I have read this, go on". A request rather than a
        /// call into the lesson, for the same reason the wave button is one - a click happens between ticks, and
        /// the lesson advances on a tick boundary.</summary>
        /// <summary>The way a wave leaving spawn point <paramref name="spawnIndex"/> would walk to the Core,
        /// cell by cell, if it set out now - what the route preview draws before a wave. Empty for a spawn
        /// point the map does not have. A read: asking changes nothing in the run.</summary>
        public int TraceEnemyRoute(int spawnIndex, List<Int2> into)
        {
            into.Clear();
            if (spawnIndex < 0 || spawnIndex >= Map.SpawnPoints.Length) return 0;
            return _paths.Trace(Map.SpawnPoints[spawnIndex], into, TileGrid.Width * TileGrid.Height);
        }

        public void RequestTutorialNext() => _tutorialNextRequested = true;

        /// <summary>Buy the research offer that names this building, on the next tick. A request for something not
        /// on offer, or not affordable then, is dropped.</summary>
        public void RequestResearch(BuildKind kind) => _researchRequested = kind;

        /// <summary>Is this building on the bar but locked behind research it can be bought with?</summary>
        public bool Researchable(BuildKind kind) => !BuildCatalog.Retired(kind) && Research.Researchable(kind);

        private BuildKind? _researchRequested;

        /// <summary>Stand the line a lesson opens with. Placed straight on the fields rather than through the
        /// build controller: it is part of the map, not something the player paid for.</summary>
        private void StandPrebuilt()
        {
            if (Map.Tutorial == null) return;

            TutorialGhost[] line = Map.Tutorial.Prebuilt;
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i].Build == BuildKind.Belt) Belts.TryPlace(line[i].Cell, line[i].Direction);
                else Machines.TryPlace(line[i].Cell, line[i].Build, line[i].Direction);
            }
        }

        /// <summary>What the lines just ticked lay down on the map: the ground a reveal opens first, then the
        /// veins that sit in it. One call because the order is the rule - a vein laid before its floor would be
        /// skipped as ground with nothing to stand on, and a room without its vein is a lesson that cannot be
        /// done. Both go only onto open cells: ground with nothing built on it, so a lesson can never bury a
        /// building or overwrite the map's own ore.</summary>
        private void LayLessonGround(int from, int to)
        {
            for (int line = from; line < to; line++)
            {
                TutorialTask task = Tutorial.TaskAt(line);
                TerrainPatch[] ground = task.AddsGround;
                for (int p = 0; p < ground.Length; p++) Terrain.Reveal(Map, ground[p]);

                ShapePatch[] ore = task.AddsOre;
                for (int p = 0; p < ore.Length; p++)
                    for (int dy = 0; dy < ore[p].Height; dy++)
                        for (int dx = 0; dx < ore[p].Width; dx++)
                        {
                            Int2 cell = new Int2(ore[p].Origin.X + dx, ore[p].Origin.Y + dy);
                            if (TileGrid.InBounds(cell) && TileGrid.Get(cell) == TileKind.Empty &&
                                Terrain.KindAt(cell) == TerrainKind.Ground)
                                Terrain.SetOre(cell, ore[p].Mineral);
                        }
            }
        }

        private bool _tutorialNextRequested;

        /// <summary>Ask for the run to restart on the next tick. The HUD's restart button calls this;
        /// the R key still goes through <see cref="InputCommand.RestartPressed"/>.</summary>
        public void RequestRestart() => _restartRequested = true;

        /// <summary>Whether the lost run can retry the current wave while keeping the factory layout.</summary>
        public bool CanRetryWave => Status == GameStatus.Lost && Waves.CurrentWave > 0;

        /// <summary>Ask to retry the current wave on the next tick, preserving buildings and belts.</summary>
        public void RequestRetryWave() => _retryWaveRequested = true;

        /// <summary>Retry the current wave in place: clear enemies and shots, restore the Core and standing
        /// machines to full health, and reopen a prep intermission before the wave that just fell.</summary>
        public bool RetryWave()
        {
            if (!CanRetryWave) return false;

            _retryWaveRequested = false;
            Enemies.Clear();
            Projectiles.Clear();
            Machines.RestoreHealth();
            Core.Hp = Core.MaxHp;
            Waves.RetryCurrentWave();
            Paused = false;
            Status = GameStatus.Playing;
            return true;
        }

        /// <summary>Would a turret of this kind standing on <paramref name="cell"/> reach the road the enemies walk?
        /// True when its range touches any tile of any gate's route - and when there is no route to reach, since then
        /// there is nothing to warn about.</summary>
        public bool TurretReachesEnemies(Int2 cell, BuildKind kind)
        {
            if (!Content.IsTurret(kind)) return true;

            if (_reachTick != TickCount)
            {
                _reachTick = TickCount;
                _reachRoute.Clear();
                for (int s = 0; s < Map.SpawnPoints.Length; s++)
                {
                    TraceEnemyRoute(s, _reachScratch);
                    _reachRoute.AddRange(_reachScratch);
                }
            }

            if (_reachRoute.Count == 0) return true;

            float range = Content.Turret(kind).Range;
            float reach = range * range;
            for (int i = 0; i < _reachRoute.Count; i++)
            {
                float dx = _reachRoute[i].X - cell.X;
                float dy = _reachRoute[i].Y - cell.Y;
                if (dx * dx + dy * dy <= reach) return true;
            }

            return false;
        }

        /// <summary>Would a placement of this kind be allowed here, aimed this way? The facing is the
        /// ghost's, because for a cutter it is what decides which tile the machine's second half needs.</summary>
        public bool CanPlace(BuildKind kind, Int2 cell, Dir direction) => _build.CanPlace(kind, cell, direction);

        /// <summary>Has this run handed this building over? The build bar hides the rest and the hotkeys ignore
        /// them; the campaign's progression is a map's operator set, and a map that teaches has its tutorial's
        /// lines on top of it. Both are asked of the one rule owner
        /// (<see cref="BuildController.IsUnlocked"/>), so a hidden tile and a dead hotkey cannot drift apart.</summary>
        public bool IsUnlocked(BuildKind kind) => !BuildCatalog.Retired(kind) && _build.IsUnlocked(kind);

        /// <summary>Is the tutorial the one gate this kind fails right now? The distinction a dead hotkey's
        /// answer needs: a lesson-locked kind deserves a word ("the lesson hands it over"), a map-locked one
        /// is not part of this run and gets silence. One rule owner again - <see cref="BuildController.LockedByTutorial"/>.</summary>
        public bool LockedByTutorial(BuildKind kind) => !BuildCatalog.Retired(kind) && _build.LockedByTutorial(kind);

        /// <summary>Does the bar carry this kind: handed over, or offered by research - the locked key with a price
        /// on it. The tiles, the digits and the clicks all read this one rule.</summary>
        public bool OnBar(BuildKind kind) => IsUnlocked(kind) || Researchable(kind);

        /// <summary>How many keys the bar carries right now: the run's set, not the content table's. A tutorial hands
        /// buildings over a line at a time, so this grows.</summary>
        public int BarCount
        {
            get
            {
                BuildKind[] kinds = Content.BuildKinds;
                int count = 0;
                for (int i = 0; i < kinds.Length; i++)
                    if (OnBar(kinds[i])) count++;
                return count;
            }
        }

        /// <summary>The kind the bar's <paramref name="index"/>'th key names, left to right; null off the end.
        /// This is a separate order from <see cref="BuildKind"/>'s ordinal on purpose: the table keeps its index for
        /// content and simulation, while the bar closes the gaps a hidden kind leaves so its keys read 1, 2, 3.</summary>
        public BuildKind? BarKindAt(int index)
        {
            if (index < 0) return null;

            BuildKind[] kinds = Content.BuildKinds;
            int shown = 0;
            for (int i = 0; i < kinds.Length; i++)
            {
                if (!OnBar(kinds[i])) continue;
                if (shown++ == index) return kinds[i];
            }

            return null;
        }

        /// <summary>Where a kind sits on the bar, or -1 when the bar does not carry it. The hotkey label and the
        /// lesson's hints read their number from here, so they agree with the key the player can press.</summary>
        public int BarIndex(BuildKind kind)
        {
            if (!OnBar(kind)) return -1;

            BuildKind[] kinds = Content.BuildKinds;
            int shown = 0;
            for (int i = 0; i < kinds.Length; i++)
            {
                if (!OnBar(kinds[i])) continue;
                if (kinds[i] == kind) return shown;
                shown++;
            }

            return -1;
        }

        /// <summary>Re-route the sorter standing on a cell - the picker's verb. False when there is no
        /// sorter there or the filter would route nothing.</summary>
        public bool SetFilter(Int2 cell, ShapeFilter filter) => _build.SetFilter(cell, filter);

        public bool TryPlace(BuildKind kind, Int2 cell, Dir direction) => _build.TryPlace(kind, cell, direction);

        /// <summary>Clear a jam or remove a building (refunding it), the way right-click does - the
        /// player's verb. The no-refund low-level removal lives on <see cref="Belts"/>.</summary>
        public bool TryRemoveBuilding(Int2 cell) => _build.Remove(cell);

        public bool CanPlaceBelt(Int2 cell) => _build.CanPlace(BuildKind.Belt, cell, Dir.East);

        public bool TryPlaceBelt(Int2 cell, Dir direction) => _build.TryPlace(BuildKind.Belt, cell, direction);

        /// <summary>Shots fired this run. The machine system is private state, so this read has no
        /// field to cross to - the one telemetry the world owns and hands out numbered.</summary>
        public int ShotsFired => _machineSystem.ShotsFired;

        private void PlaceCore(Int2 cell)
        {
            // The whole footprint is Core tiles, so nothing can be built on or under it.
            for (int y = 0; y < CoreState.Size; y++)
            {
                for (int x = 0; x < CoreState.Size; x++)
                {
                    TileGrid.Set(new Int2(cell.X + x, cell.Y + y), TileKind.Core);
                }
            }

            Core = new CoreState { Cell = cell, Hp = Config.CoreMaxHp, MaxHp = Config.CoreMaxHp };
        }
    }
}
