using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace XCity
{
    public sealed partial class CitySimulation
    {
        private const int TrafficInterval = 30;
        private const int TrafficClusterSize = 8;
        private const int TrafficFrameBudget = 4096;
        private const int TrafficSearchesPerBatch = 300;
        private const int BackgroundClusterThreshold = 48;
        private const int RoadStepCost = 10;
        private const int MaxCommuteCost = 120 * RoadStepCost;
        // Stagger departures over three waves when comparing assigned trips to road capacity.
        private const int CommuteWaves = 3;
        internal const int BusyRoadLoad = 70;
        internal const int JammedRoadLoad = 100;
        private TrafficCalculation _trafficCalculation;
        private TrafficResult _trafficResult;
        private TrafficResult _trafficBuffer;
        private Task<bool> _trafficWorker;
        private CancellationTokenSource _trafficCancellation;
        private bool _trafficDirty = true;
        private long _nextTrafficTick;

        internal bool DeferTraffic { get; set; }
        internal int TrafficVersion { get; private set; }

        /// <summary>Percent of road capacity used. Lots read the busiest adjacent road.</summary>
        public int GetTrafficLoad(int x, int z)
        {
            if (_trafficResult == null || !IsInBounds(x, z)) return 0;
            if (_cells[x, z].Type == CellType.Road) return Load(x, z);
            int highest = 0;
            if (x > 0) highest = Math.Max(highest, Load(x - 1, z));
            if (x + 1 < GridSize) highest = Math.Max(highest, Load(x + 1, z));
            if (z > 0) highest = Math.Max(highest, Load(x, z - 1));
            if (z + 1 < GridSize) highest = Math.Max(highest, Load(x, z + 1));
            return highest;

            int Load(int nx, int nz)
            {
                CityCell road = _cells[nx, nz];
                return road.Type == CellType.Road
                    ? _trafficResult.RoadLoad[CellIndex(nx, nz)]
                    : 0;
            }
        }

        internal int EmploymentAt(int x, int z) =>
            _trafficResult != null && IsInBounds(x, z) ? _trafficResult.Employment[CellIndex(x, z)] : 0;

        // Average cost for a staffed trip, expressed in uncongested road tiles.
        internal int GetCommuteTime(int x, int z) =>
            _trafficResult != null && IsInBounds(x, z) ? _trafficResult.Commute[CellIndex(x, z)] : 0;

        private void InvalidateTraffic()
        {
            _trafficDirty = true;
            if (_trafficWorker != null) _trafficCancellation.Cancel();
            else _trafficCalculation?.Cancel();
        }

        internal void CancelTrafficWork() => InvalidateTraffic();

        private void RefreshTraffic()
        {
            if (DeferTraffic) return;
            while (!AdvanceTraffic(int.MaxValue)) { }
        }

        // The Unity update loop calls this even while time is paused. Tick() in the stand-alone simulation
        // drains the same calculation before proceeding, so routing and publication order are identical.
        internal bool AdvanceTraffic(int budget = TrafficFrameBudget) => AdvanceTraffic(budget, background: false);

        internal bool AdvanceTrafficFrame() => AdvanceTraffic(TrafficFrameBudget, background: true);

        private bool AdvanceTraffic(int budget, bool background)
        {
            if (!_trafficDirty && TickCount < _nextTrafficTick) return true;
            if (_trafficWorker != null)
            {
                if (!_trafficWorker.IsCompleted) return false;
                bool current = _trafficWorker.GetAwaiter().GetResult() && !_trafficCancellation.IsCancellationRequested;
                _trafficWorker = null;
                _trafficCancellation.Dispose();
                _trafficCancellation = null;
                if (current) return CommitTraffic();
                _trafficCalculation.Cancel();
            }
            RefreshPower();
            _trafficCalculation ??= new TrafficCalculation(this);
            _trafficBuffer ??= new TrafficResult();
            if (!_trafficCalculation.Active) _trafficCalculation.Begin(_trafficBuffer);
            if (!_trafficCalculation.Prepare(ref budget)) return false;
            if (background && _trafficCalculation.UseWorker)
            {
                // Only the preparation phase reads the live city. The worker owns its graph copy
                // and output buffer until completion or cancellation.
                TrafficCalculation calculation = _trafficCalculation;
                _trafficCancellation = new CancellationTokenSource();
                CancellationToken token = _trafficCancellation.Token;
                _trafficWorker = Task.Run(() =>
                {
                    while (!token.IsCancellationRequested)
                        if (calculation.Advance(TrafficFrameBudget)) return true;
                    return false;
                });
                return false;
            }
            return _trafficCalculation.Advance(budget) && CommitTraffic();
        }

        private bool CommitTraffic()
        {
            TrafficResult previous = _trafficResult;
            _trafficResult = _trafficBuffer;
            _trafficBuffer = previous;
            _trafficDirty = false;
            _nextTrafficTick = TickCount + TrafficInterval;
            TrafficVersion++;
            UpdateEmploymentPercent();
            return true;
        }

        private void UpdateEmploymentPercent() =>
            EmploymentPercent = Jobs == 0 ? 100 : Math.Min(100, (_trafficResult?.FilledJobs ?? 0) * 100 / Jobs);

        private sealed class TrafficResult
        {
            internal readonly int[] RoadLoad = new int[GridSize * GridSize];
            internal readonly byte[] Employment = new byte[GridSize * GridSize];
            internal readonly ushort[] Commute = new ushort[GridSize * GridSize];
            internal int FilledJobs;

            internal void Clear()
            {
                Array.Clear(RoadLoad, 0, RoadLoad.Length);
                Array.Clear(Employment, 0, Employment.Length);
                Array.Clear(Commute, 0, Commute.Length);
                FilledJobs = 0;
            }
        }

        private sealed class TrafficCalculation
        {
            private struct Cluster
            {
                internal int Road;
                internal int Workers;
                internal int Jobs;
                internal int WorkerAccessCost;
                internal int JobAccessCost;
                internal int FirstFilled;
                internal int FirstAssigned;
                internal int Filled;
                internal int Assigned;
                internal int DistributedWorkers;
                internal int DistributedJobs;
                internal long CommuteTotal;
            }

            private readonly CitySimulation _city;
            private readonly List<Cluster> _clusters = new List<Cluster>();
            private readonly Dictionary<int, int> _clusterByRoad = new Dictionary<int, int>();
            private readonly List<(int Lot, int Cluster, int Road, int Count, bool Home)> _lots =
                new List<(int, int, int, int, bool)>();
            private readonly int[] _representative = new int[GridSize * GridSize];
            private readonly int[] _localParent = new int[GridSize * GridSize];
            private readonly RoadConnections[] _exits = new RoadConnections[GridSize * GridSize];
            private readonly byte[] _capacity = new byte[GridSize * GridSize];
            private readonly int[] _localRoads = new int[TrafficClusterSize * TrafficClusterSize];
            private readonly int[] _firstFlow = new int[GridSize * GridSize];
            private readonly List<int> _loadedRoads = new List<int>();
            private readonly int[] _seen = new int[GridSize * GridSize];
            private readonly int[] _distance = new int[GridSize * GridSize];
            private readonly int[] _parent = new int[GridSize * GridSize];
            private readonly List<(int Road, int Cost)> _frontier = new List<(int, int)>();
            private TrafficResult _result;
            private HashSet<int>.Enumerator _roads;
            private int _consumer, _source, _workers, _workerCount, _jobsLeft, _jobCount, _lot, _pass, _search, _loadedRoad;
            private bool _distributing;
            private bool _roadsCopied;
            internal bool Active { get; private set; }
            internal bool UseWorker => HasCommuters && _clusters.Count >= BackgroundClusterThreshold;
            private bool HasCommuters => _jobCount != 0 && _workerCount != 0;

            internal TrafficCalculation(CitySimulation city) => _city = city;

            internal void Cancel() => Active = false;

            internal void Begin(TrafficResult result)
            {
                _result = result;
                result.Clear();
                Array.Clear(_representative, 0, _representative.Length);
                Array.Clear(_firstFlow, 0, _firstFlow.Length);
                _clusters.Clear();
                _clusterByRoad.Clear();
                _lots.Clear();
                _loadedRoads.Clear();
                _frontier.Clear();
                _consumer = _source = _workers = _workerCount = _jobsLeft = _jobCount = _lot = _pass = _loadedRoad = 0;
                _distributing = false;
                _roadsCopied = false;
                _roads = _city._utilityRoads.GetEnumerator();
                Active = true;
            }

            internal bool Prepare(ref int budget)
            {
                while (budget > 0 && _consumer < _city._orderedConsumers.Count)
                {
                    CollectLot(_city._orderedConsumers[_consumer++]);
                    budget--;
                }
                if (_consumer != _city._orderedConsumers.Count) return false;
                if (!HasCommuters) return true;
                while (!_roadsCopied && budget > 0)
                {
                    if (!_roads.MoveNext())
                    {
                        _jobsLeft = _jobCount;
                        _roadsCopied = true;
                        break;
                    }
                    int road = _roads.Current;
                    int x = road / GridSize, z = road % GridSize;
                    _exits[road] = _city.Roads.GetVehicleExits(x, z);
                    _capacity[road] = (byte)RoadCatalog.Capacity(_city._cells[x, z].RoadType);
                    budget--;
                }
                return _roadsCopied;
            }

            internal bool Advance(int budget)
            {
                int searches = 0;
                while (budget > 0)
                {
                    if (_distributing)
                    {
                        if (_lot < _lots.Count) DistributeLot();
                        else if (_pass == 0)
                        {
                            _pass = 1;
                            _lot = _source = _workers = 0;
                            _jobsLeft = HasCommuters ? _jobCount : 0;
                            _distributing = false;
                        }
                        else
                        {
                            _pass = 2;
                            _distributing = false;
                        }
                    }
                    else if (_pass < 2)
                    {
                        if ((_source == _clusters.Count && (_workers == 0 || _frontier.Count == 0)) || _jobsLeft == 0)
                        {
                            _distributing = true;
                            _frontier.Clear();
                        }
                        else if (_workers == 0 || _frontier.Count == 0)
                        {
                            if (_workers == 0 && _frontier.Count != 0) _frontier.Clear();
                            if (searches == TrafficSearchesPerBatch) return false;
                            StartNextSearch();
                            searches++;
                        }
                        else VisitRoad();
                    }
                    else if (_loadedRoad < _loadedRoads.Count)
                    {
                        int road = _loadedRoads[_loadedRoad++];
                        _result.RoadLoad[road] = PercentLoad(road, _result.RoadLoad[road]);
                    }
                    else
                    {
                        Active = false;
                        return true;
                    }
                    budget--;
                }
                return false;
            }

            private void CollectLot(int lot)
            {
                int x = lot / GridSize, z = lot % GridSize;
                CityCell cell = _city._cells[x, z];
                bool home = cell.Type == CellType.Residential;
                int count = home ? BuildingCatalog.Residents(cell) * WorkforcePercent / 100 :
                    _city.OperatingJobs(x, z, cell);
                if (count == 0 || _city._cellComponent[lot] == 0) return;

                RoadConnections access = _city.Roads.GetAccess(x, z);
                for (int direction = 0; direction < 4; direction++)
                {
                    if (((int)access & (1 << direction)) == 0) continue;
                    int road = lot + Step(direction);
                    if (_city._roadComponent[road] != _city._cellComponent[lot]) continue;
                    int representative = Representative(road);
                    if (!_clusterByRoad.TryGetValue(representative, out int group))
                    {
                        group = _clusters.Count;
                        _clusterByRoad.Add(representative, group);
                        _clusters.Add(new Cluster { Road = representative });
                    }
                    Cluster cluster = _clusters[group];
                    int accessCost = 0;
                    for (int index = road; index != representative; index = _localParent[index])
                        accessCost += RoadStepCost;
                    if (home)
                    {
                        cluster.Workers += count;
                        cluster.WorkerAccessCost += accessCost * count;
                        _workerCount += count;
                    }
                    else
                    {
                        cluster.Jobs += count;
                        cluster.JobAccessCost += accessCost * count;
                        _jobCount += count;
                    }
                    _clusters[group] = cluster;
                    _lots.Add((lot, group, road, count, home));
                    return;
                }
            }

            // Merge only road entrances that can reach one another in both directions inside the same 8x8 patch.
            // Different sides of a one-way road, bridges and disconnected streets keep independent route seeds.
            private int Representative(int road)
            {
                if (_representative[road] != 0) return _representative[road] - 1;
                int patchX = road / GridSize / TrafficClusterSize;
                int patchZ = road % GridSize / TrafficClusterSize;
                int count = 1;
                _localRoads[0] = road;
                _representative[road] = -1;
                _localParent[road] = -1;
                for (int i = 0; i < count; i++)
                {
                    int index = _localRoads[i];
                    RoadConnections exits = _city.Roads.GetVehicleExits(index / GridSize, index % GridSize);
                    for (int direction = 0; direction < 4; direction++)
                    {
                        if (((int)exits & (1 << direction)) == 0) continue;
                        int next = index + Step(direction);
                        int x = next / GridSize, z = next % GridSize;
                        if (_representative[next] != 0 || x / TrafficClusterSize != patchX || z / TrafficClusterSize != patchZ)
                            continue;
                        if (((int)_city.Roads.GetVehicleExits(x, z) & (1 << (direction ^ 1))) == 0) continue;
                        _representative[next] = -1;
                        _localParent[next] = index;
                        _localRoads[count++] = next;
                    }
                }
                for (int i = 0; i < count; i++) _representative[_localRoads[i]] = road + 1;
                return road;
            }

            private void StartNextSearch()
            {
                Cluster source = _clusters[_source++];
                _workers = source.Workers;
                if (_workers == 0) return;
                if (++_search == int.MaxValue)
                {
                    Array.Clear(_seen, 0, _seen.Length);
                    _search = 1;
                }
                Queue(source.Road, TravelCost(source.Road), -1);
            }

            private void VisitRoad()
            {
                var (road, cost) = Pop();
                if (cost != _distance[road]) return;
                if (_clusterByRoad.TryGetValue(road, out int destination))
                {
                    Cluster target = _clusters[destination];
                    int filled = _pass == 0 ? target.FirstFilled : target.Filled;
                    int count = Math.Min(_workers, target.Jobs - filled);
                    Cluster source = _clusters[_source - 1];
                    if (count > 0 && cost + source.WorkerAccessCost / source.Workers +
                        target.JobAccessCost / target.Jobs <= MaxCommuteCost)
                    {
                        _jobsLeft -= count;
                        _workers -= count;
                        for (int index = road; index >= 0; index = _parent[index]) AddFlow(index, count);
                        if (_pass == 0)
                        {
                            target.FirstFilled += count;
                            _clusters[destination] = target;
                            source = _clusters[_source - 1];
                            source.FirstAssigned += count;
                            _clusters[_source - 1] = source;
                        }
                        else
                        {
                            target.Filled += count;
                            _clusters[destination] = target;
                            source = _clusters[_source - 1];
                            source.Assigned += count;
                            source.CommuteTotal += (long)cost * count;
                            _clusters[_source - 1] = source;
                            _result.FilledJobs += count;
                        }
                        if (_workers == 0 || _jobsLeft == 0) return;
                    }
                }

                RoadConnections exits = _exits[road];
                for (int direction = 0; direction < 4; direction++)
                {
                    if (((int)exits & (1 << direction)) == 0) continue;
                    int next = road + Step(direction);
                    int nextCost = cost + TravelCost(next);
                    if (nextCost <= MaxCommuteCost && (_seen[next] != _search || nextCost < _distance[next]))
                        Queue(next, nextCost, road);
                }
            }

            private int TravelCost(int road)
            {
                if (_pass == 0) return RoadStepCost;
                int excess = Math.Max(0, PercentLoad(road, _firstFlow[road]) - JammedRoadLoad);
                return RoadStepCost + Math.Min(30, (excess + 9) / 10);
            }

            private int PercentLoad(int road, int flow) => (int)(flow * 100L / (CommuteWaves * _capacity[road]));

            private void AddFlow(int road, int count)
            {
                if (_pass == 0) _firstFlow[road] += count;
                else
                {
                    if (_result.RoadLoad[road] == 0) _loadedRoads.Add(road);
                    _result.RoadLoad[road] += count;
                }
            }

            private void DistributeLot()
            {
                var (lot, group, road, count, home) = _lots[_lot++];
                Cluster cluster = _clusters[group];
                int assigned = home
                    ? (_pass == 0 ? cluster.FirstAssigned : cluster.Assigned)
                    : (_pass == 0 ? cluster.FirstFilled : cluster.Filled);
                int total = home ? cluster.Workers : cluster.Jobs;
                int previous = home ? cluster.DistributedWorkers : cluster.DistributedJobs;
                int next = previous + count;
                int trips = (int)((long)next * assigned / total - (long)previous * assigned / total);
                if (home) cluster.DistributedWorkers = next == total ? 0 : next;
                else cluster.DistributedJobs = next == total ? 0 : next;
                _clusters[group] = cluster;

                int localCost = 0;
                for (int index = road; trips > 0 && index != cluster.Road; index = _localParent[index])
                {
                    AddFlow(index, trips);
                    localCost += TravelCost(index);
                }
                if (_pass == 0) return;
                if (!home) _result.Employment[lot] = (byte)(trips * 100 / count);
                else if (trips > 0)
                    _result.Commute[lot] = (ushort)((cluster.CommuteTotal / cluster.Assigned + localCost) / RoadStepCost);
            }

            private static int Step(int direction) => direction switch { 0 => -GridSize, 1 => GridSize, 2 => -1, _ => 1 };

            private static bool Before((int Road, int Cost) a, (int Road, int Cost) b) =>
                a.Cost < b.Cost || (a.Cost == b.Cost && a.Road < b.Road);

            private void Queue(int road, int cost, int parent)
            {
                _seen[road] = _search;
                _distance[road] = cost;
                _parent[road] = parent;
                var entry = (road, cost);
                int index = _frontier.Count;
                _frontier.Add(entry);
                while (index > 0)
                {
                    int above = (index - 1) / 2;
                    if (!Before(entry, _frontier[above])) break;
                    _frontier[index] = _frontier[above];
                    index = above;
                }
                _frontier[index] = entry;
            }

            private (int Road, int Cost) Pop()
            {
                var result = _frontier[0];
                int end = _frontier.Count - 1;
                var last = _frontier[end];
                _frontier.RemoveAt(end);
                if (end == 0) return result;
                int index = 0;
                while (index * 2 + 1 < end)
                {
                    int below = index * 2 + 1;
                    if (below + 1 < end && Before(_frontier[below + 1], _frontier[below])) below++;
                    if (!Before(_frontier[below], last)) break;
                    _frontier[index] = _frontier[below];
                    index = below;
                }
                _frontier[index] = last;
                return result;
            }
        }
    }
}
