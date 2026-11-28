using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Xunit;
using static XCity.Tests.NetworkTests;

namespace XCity.Tests
{
    public sealed class TrafficTests
    {
        [Fact]
        public void CommuteRequiresLegalDirectionEvenWithinOneRoadNetwork()
        {
            var (x, z) = FindLand(196, 3, 15);
            var cells = StraightStreet(x, z, 15);
            cells[(x + 2, z + 2)] = Plant;
            cells[(x, z)] = Apartment(2);
            cells[(x, z + 14)] = Factory();
            for (int dz = 0; dz < 15; dz++)
                cells[(x + 1, z + dz)] = new CityCell
                {
                    Type = CellType.Road, RoadType = RoadType.OneWay, OneWayExit = RoadConnections.South
                };

            var blocked = City(cells);
            Assert.Equal(0, blocked.EmploymentAt(x, z + 14));
            Assert.Equal(0, blocked.GetTrafficLoad(x + 1, z + 8));
            for (int dz = 0; dz < 15; dz++)
            {
                CityCell road = cells[(x + 1, z + dz)];
                road.OneWayExit = RoadConnections.North;
                cells[(x + 1, z + dz)] = road;
            }

            var reachable = City(cells);
            Assert.Equal(100, reachable.EmploymentAt(x, z + 14));
            Assert.Equal(44, reachable.GetTrafficLoad(x + 1, z + 8));
            Assert.True(reachable.GetCommuteTime(x, z) > 0);
        }

        [Fact]
        public void SecondPassUsesABypassWhenTheShorterStreetIsOverloaded()
        {
            var (x, z) = FindLand(196, 5, 25);
            var cells = StraightStreet(x, z, 25);
            cells[(x, z)] = Apartment(3);
            cells[(x, z + 1)] = Apartment(3);
            cells[(x, z + 22)] = Factory();
            cells[(x, z + 23)] = Factory();
            cells[(x, z + 24)] = Factory();
            cells[(x + 2, z)] = Plant;
            for (int dz = 3; dz <= 21; dz++) cells[(x + 3, z + dz)] = Road;
            cells[(x + 2, z + 3)] = Road;
            cells[(x + 2, z + 21)] = Road;

            var city = City(cells);
            Assert.True(city.GetTrafficLoad(x + 3, z + 12) > 0);
            Assert.Equal(100, city.EmploymentAt(x, z + 23));
            Assert.Equal(100, city.EmploymentAt(x, z + 24));
        }

        [Fact]
        public void DistantJobsHaveLessStaffingAndPayLessBusinessTax()
        {
            var (x, z) = FindLand(196, 3, 145);
            var cells = StraightStreet(x, z, 145);
            cells[(x, z)] = Apartment(3);
            cells[(x + 2, z)] = Plant;
            cells[(x, z + 144)] = Factory();
            var distant = City(cells);
            distant.Tick();
            Assert.Equal(0, distant.EmploymentAt(x, z + 144));

            cells.Remove((x, z + 144));
            cells[(x, z + 6)] = Factory();
            var nearby = City(cells);
            nearby.Tick();
            Assert.Equal(100, nearby.EmploymentAt(x, z + 6));
            Assert.True(nearby.LastBudget.IndustrialTax > distant.LastBudget.IndustrialTax);
        }

        [Fact]
        public void BatchesPublishTogetherAndDiscardWorkAfterRoadEdits()
        {
            var (x, z) = FindLand(196, 3, 25);
            var cells = StraightStreet(x, z, 25);
            cells[(x, z)] = Apartment(3);
            cells[(x, z + 24)] = Factory();
            cells[(x + 2, z)] = Plant;
            cells[(x + 2, z + 24)] = Plant;
            var deferred = City(cells, deferTraffic: true);
            Assert.False(deferred.AdvanceTraffic(5));
            Assert.Equal(0, deferred.TrafficVersion);
            Assert.Equal(0, deferred.GetTrafficLoad(x + 1, z + 12));
            Assert.True(deferred.TrySetCell(x + 1, z + 12, CellType.Empty));
            while (!deferred.AdvanceTraffic(5)) Assert.Equal(0, deferred.TrafficVersion);
            Assert.Equal(1, deferred.TrafficVersion);
            Assert.Equal(0, deferred.EmploymentAt(x, z + 24));

            Assert.True(deferred.TryUndoBuild());
            while (!deferred.AdvanceTraffic(5)) Assert.Equal(1, deferred.TrafficVersion);
            Assert.Equal(2, deferred.TrafficVersion);
            Assert.True(CitySimulation.TryRestore(deferred.CreateSnapshot(), out var reloaded));
            Assert.Equal(100, deferred.EmploymentAt(x, z + 24));
            Assert.Equal(deferred.EmploymentAt(x, z + 24), reloaded.EmploymentAt(x, z + 24));
            for (int dz = 0; dz < 25; dz++)
                Assert.Equal(deferred.GetTrafficLoad(x + 1, z + dz), reloaded.GetTrafficLoad(x + 1, z + dz));
        }

        [Fact]
        public async Task BackgroundRoutingDiscardsACompletedResultIfRoadsChanged()
        {
            const int length = 56;
            var (x, z) = FindLand(196, 3, length);
            var cells = StraightStreet(x, z, length);
            cells[(x + 2, z)] = Plant;
            for (int dz = 0; dz < length; dz++)
            {
                cells[(x + 1, z + dz)] = new CityCell
                {
                    Type = CellType.Road, RoadType = RoadType.OneWay, OneWayExit = RoadConnections.North
                };
                cells[(x, z + dz)] = dz % 2 == 0 ? Apartment(1) : Factory();
            }

            var city = City(cells, deferTraffic: true);
            Assert.False(city.AdvanceTrafficFrame());
            Assert.Equal(0, city.TrafficVersion);
            Assert.True(city.TrySetCell(x + 1, z + 1, CellType.Empty));
            var timeout = Stopwatch.StartNew();
            while (!city.AdvanceTrafficFrame())
            {
                Assert.True(timeout.ElapsedMilliseconds < 10000, "Routing did not finish after the road edit.");
                await Task.Delay(1);
            }
            Assert.Equal(1, city.TrafficVersion);
            Assert.Equal(0, city.EmploymentAt(x, z + 1));
            Assert.Equal(0, city.GetTrafficLoad(x + 1, z));
        }

        private static Dictionary<(int X, int Z), CityCell> StraightStreet(int x, int z, int length)
        {
            var cells = new Dictionary<(int, int), CityCell>();
            for (int dz = 0; dz < length; dz++) cells[(x + 1, z + dz)] = Road;
            return cells;
        }
    }
}
