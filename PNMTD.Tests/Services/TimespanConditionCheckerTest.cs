using PNMTD.Lib.Helper;
using Microsoft.Extensions.Hosting;
using PNMTD.Data;
using PNMTD.Lib.Models;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;
using PNMTD.Models.Poco.Extensions;
using PNMTD.Tasks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PNMTD.Tests.Services
{
    [TestClass]
    public class TimespanConditionCheckerTest
    {
        private HttpClient _client;

        public static readonly TestApp _factory = new TestApp();

        // Its job runner and background tasks stop with it: left running, they work on the shared database through
        // later classes, and claim their queued MikroTik commands with the real SSH connector.
        [ClassCleanup]
        public static void Cleanup() => _factory.Dispose();

        [TestInitialize]
        public void Init()
        {
            _client = _factory.Client();
        }

        private PnmtdDbContext Db
        {
            get
            {
                return _factory.DbTestHelper.DbContext;
            }
        }

        public const string ONE_WITHIN_TIMESPAN_MARKER = "One within timespan 1";

        public const string ALL_WITHIN_TIMESPAN_MARKER = "All within timespan 1";

        /// <summary>
        /// The next midnight on the wall clock of the app's time zone. Rounding up to the next hour and adding the hours left to
        /// 24 gave the midnight after next during the day's last hour, and the events placed a day after now then came before
        /// the evaluation they had to follow (CI, 1.14.1). The events after the first evaluation are placed from it, not
        /// from the machine's clock. The old one also carried the seconds of now, which put the next day's evaluation a few
        /// milliseconds past the 24 hours the interval needs; the tests evaluate the next day at 00:01 now.
        /// </summary>
        private static DateTime NextLocalMidnight() => Clock.LocalNow.Date.AddDays(1);
        private (SensorEntity, EventEntity) PopulateDB(HostEntity host, string marker, 
            SensorType sensorType, int numOfSuccess = 1, int numOfFailures = 2)
        {
            var sensor = new SensorEntity()
            {
                Created = DateTime.Now,
                Enabled = true,
                GracePeriod = 0,
                Interval = 0,
                Id = Guid.NewGuid(),
                Ignore = false,
                Name = marker,
                OlderSiblingId = null,
                Parameters = "daily",
                ParentId = host.Id,
                Parent = host,
                Source = "",
                TextId = "",
                Type = sensorType
            };
            sensor.SetNewSecretToken();
            Db.Sensors.Add(sensor);
            Db.SaveChanges();
            EventEntity lastSuccessEvent = null;
            for(int a = 1; a <= numOfSuccess; a++)
            {
                var successfullEvent = new EventEntity()
                {
                    Created = DateTime.Now.AddMinutes(-30),
                    Code = 200,
                    Id = Guid.NewGuid(),
                    Message = "OK",
                    Sensor = sensor,
                    SensorId = sensor.Id,
                    Source = ""
                };
                Db.Events.Add(successfullEvent);
                lastSuccessEvent = successfullEvent;
            }
            
            for (int a = 1; a <= numOfFailures; a++)
            {
                var failedEvent = new EventEntity()
                {
                    Created = DateTime.Now.AddMinutes(-35 * a),
                    Code = 500,
                    Id = Guid.NewGuid(),
                    Message = "FAIL",
                    Sensor = sensor,
                    SensorId = sensor.Id,
                    Source = ""
                };
                Db.Events.Add(failedEvent);
            }
            Db.SaveChanges();
            return (sensor, lastSuccessEvent);
        }

        [TestMethod]
        public void T01_ONE_WITHIN_TIMESPAN()
        {
            var host = Db.Hosts.First();
            var tuple = PopulateDB(host, ONE_WITHIN_TIMESPAN_MARKER, SensorType.ONE_WITHIN_TIMESPAN);
            var successfullEvent = tuple.Item2;
            var sensor = tuple.Item1;
            var shouldBeSuccessfullEvent = Db.Events.Where(e => e.SensorId == sensor.Id).OrderByDescending(e => e.Created).First();
            Assert.AreEqual(successfullEvent.Id, shouldBeSuccessfullEvent.Id);
            // The next midnight on the wall clock of the app's time zone, as an instant.
            var localNow = NextLocalMidnight();
            var now = Clock.ToUtc(localNow);
            TimespanConditionsCheckTask.ProcessSensor(null, Db, sensor, 
                PNMTStatusCodes.ONE_WITHIN_TIMESPAN_OK, PNMTStatusCodes.ONE_WITHIN_TIMESPAN_FAILED,
                now: now);
            Db.SaveChanges();
            var shouldBeOkEvent = Db.Events.Where(e => e.SensorId == sensor.Id).OrderByDescending(e => e.Created).First();
            Assert.AreNotEqual(successfullEvent.Id, shouldBeOkEvent.Id);
            Assert.AreEqual(PNMTStatusCodes.ONE_WITHIN_TIMESPAN_OK, shouldBeOkEvent.Code);
        }

        [TestMethod]
        public void T02_ONE_WITHIN_TIMESPAN()
        {
            var host = Db.Hosts.Where(h => h.Sensors.Any(x => x.Name == ONE_WITHIN_TIMESPAN_MARKER)).FirstOrDefault();
            if(host == null)
            {
                host = Db.Hosts.First();
                PopulateDB(host, ONE_WITHIN_TIMESPAN_MARKER, SensorType.ONE_WITHIN_TIMESPAN);
            }

            var sensor = host.Sensors.Where(s => s.Name == ONE_WITHIN_TIMESPAN_MARKER).First();

            for (int a = 1; a <= 2; a++)
            {
                var failedEvent = new EventEntity()
                {
                    Created = Clock.ToUtc(NextLocalMidnight()).AddMinutes(30 * a),
                    Code = 501,
                    Id = Guid.NewGuid(),
                    Message = "FAIL",
                    Sensor = sensor,
                    SensorId = sensor.Id,
                    Source = ""
                };
                Db.Events.Add(failedEvent);
            }
            Db.SaveChanges();

            var shouldBeFailedEvent = Db.Events.Where(e => e.SensorId == sensor.Id).OrderByDescending(e => e.Created).First();
            Assert.AreEqual(501, shouldBeFailedEvent.Code);
            // The next midnight on the wall clock of the app's time zone, as an instant.
            var localNow = NextLocalMidnight();
            var now = Clock.ToUtc(localNow);
            // The next day's evaluation, a minute in: more than the day the interval needs since the first (TimespanDifBiggerThenInterval).
            now = Clock.ToUtc(localNow.AddDays(1).AddMinutes(1));
            TimespanConditionsCheckTask.ProcessSensor(null, Db, sensor,
                PNMTStatusCodes.ONE_WITHIN_TIMESPAN_OK, PNMTStatusCodes.ONE_WITHIN_TIMESPAN_FAILED,
                now: now);
            Db.SaveChanges();
            var shouldBeFailedEvent2 = Db.Events.Where(e => e.SensorId == sensor.Id).OrderByDescending(e => e.Created).First();
            Assert.AreEqual(PNMTStatusCodes.ONE_WITHIN_TIMESPAN_FAILED, shouldBeFailedEvent2.Code);
        }

        [TestMethod]
        public void T03_ALL_WITHIN_TIMESPAN()
        {
            var host = Db.Hosts.First();
            var tuple = PopulateDB(host, ALL_WITHIN_TIMESPAN_MARKER, SensorType.ALL_WITHIN_TIMESPAN);
            var successfullEvent = tuple.Item2;
            var sensor = tuple.Item1;
            var shouldBeSuccessfullEvent = Db.Events.Where(e => e.SensorId == sensor.Id).OrderByDescending(e => e.Created).First();
            Assert.AreEqual(successfullEvent.Id, shouldBeSuccessfullEvent.Id);
            // The next midnight on the wall clock of the app's time zone, as an instant.
            var localNow = NextLocalMidnight();
            var now = Clock.ToUtc(localNow);
            TimespanConditionsCheckTask.ProcessSensor(null, Db, sensor,
                PNMTStatusCodes.ALL_WITHIN_TIMESPAN_OK, PNMTStatusCodes.ALL_WITHIN_TIMESPAN_FAILED,
                now: now);
            Db.SaveChanges();
            var shouldBeOkEvent = Db.Events.Where(e => e.SensorId == sensor.Id).OrderByDescending(e => e.Created).First();
            Assert.AreNotEqual(successfullEvent.Id, shouldBeOkEvent.Id);
            Assert.AreEqual(PNMTStatusCodes.ALL_WITHIN_TIMESPAN_FAILED, shouldBeOkEvent.Code);
        }

        [TestMethod]
        public void T04_ALL_WITHIN_TIMESPAN()
        {
            var host = Db.Hosts.Where(h => h.Sensors.Any(x => x.Name == ALL_WITHIN_TIMESPAN_MARKER)).FirstOrDefault();
            if (host == null)
            {
                host = Db.Hosts.First();
                PopulateDB(host, ALL_WITHIN_TIMESPAN_MARKER, SensorType.ALL_WITHIN_TIMESPAN);
            }

            var sensor = host.Sensors.Where(s => s.Name == ALL_WITHIN_TIMESPAN_MARKER).First();

            for (int a = 1; a <= 2; a++)
            {
                var successEvent = new EventEntity()
                {
                    Created = Clock.ToUtc(NextLocalMidnight()).AddMinutes(30 * a),
                    Code = 201,
                    Id = Guid.NewGuid(),
                    Message = "SUCCESS",
                    Sensor = sensor,
                    SensorId = sensor.Id,
                    Source = ""
                };
                Db.Events.Add(successEvent);
            }
            Db.SaveChanges();

            // The next midnight on the wall clock of the app's time zone, as an instant.
            var localNow = NextLocalMidnight();
            var now = Clock.ToUtc(localNow);
            // The next day's evaluation, a minute in: more than the day the interval needs since the first (TimespanDifBiggerThenInterval).
            now = Clock.ToUtc(localNow.AddDays(1).AddMinutes(1));
            TimespanConditionsCheckTask.ProcessSensor(null, Db, sensor,
                PNMTStatusCodes.ALL_WITHIN_TIMESPAN_OK, PNMTStatusCodes.ALL_WITHIN_TIMESPAN_FAILED,
                now: now);
            Db.SaveChanges();
            var shouldBeOkEvent = Db.Events.Where(e => e.SensorId == sensor.Id).OrderByDescending(e => e.Created).First();
            Assert.AreEqual(PNMTStatusCodes.ALL_WITHIN_TIMESPAN_OK, shouldBeOkEvent.Code);
        }

        [TestMethod]
        public void T05_NOT_YET()
        {
            var host = Db.Hosts.First();
            var tuple = PopulateDB(host, ALL_WITHIN_TIMESPAN_MARKER, SensorType.ALL_WITHIN_TIMESPAN, numOfSuccess: 1, numOfFailures: 0);
            var successfullEvent = tuple.Item2;
            var sensor = tuple.Item1;
            var shouldBeSuccessfullEvent = Db.Events.Where(e => e.SensorId == sensor.Id).OrderByDescending(e => e.Created).First();
            Assert.AreEqual(successfullEvent.Id, shouldBeSuccessfullEvent.Id);
            // The next midnight on the wall clock of the app's time zone, as an instant.
            var localNow = NextLocalMidnight();
            var now = Clock.ToUtc(localNow);
            TimespanConditionsCheckTask.ProcessSensor(null, Db, sensor,
                PNMTStatusCodes.ALL_WITHIN_TIMESPAN_OK, PNMTStatusCodes.ALL_WITHIN_TIMESPAN_FAILED,
                now: now);
            Db.SaveChanges();
            var successEvent = new EventEntity()
            {
                Created = now.AddMinutes(30),
                Code = 201,
                Id = Guid.NewGuid(),
                Message = "SUCCESS",
                Sensor = sensor,
                SensorId = sensor.Id,
                Source = ""
            };
            Db.Events.Add(successEvent);
            TimespanConditionsCheckTask.ProcessSensor(null, Db, sensor,
                PNMTStatusCodes.ALL_WITHIN_TIMESPAN_OK, PNMTStatusCodes.ALL_WITHIN_TIMESPAN_FAILED,
                now: now);
            Db.SaveChanges();
            var shouldBeOkEvent = Db.Events.Where(e => e.SensorId == sensor.Id).OrderByDescending(e => e.Created).First();
            Assert.AreEqual(successEvent.Id, shouldBeOkEvent.Id);
        }

    }
}
