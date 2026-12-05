using Microsoft.EntityFrameworkCore;
using PNMTD.Data;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PNMTD.Tests.Entities
{
    [TestClass]
    public class SensorEntityTest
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

        public PnmtdDbContext Db { get
            {
                return _factory.DbTestHelper.DbContext;
            } 
        }

        [TestMethod]
        public void CreateSensorEntitySibling()
        {
            var host = Db.Hosts.First();
            var olderSensor = new SensorEntity()
            {
                Id = Guid.NewGuid(),
                Created = DateTime.Now,
                Enabled = true,
                Name = $"Encapsulated",
                Parent = host,
                Type = SensorType.ENCAPSULADED,
                Interval = 60,
                GracePeriod = 60,
                SecretWriteToken = ""
                
            };
            Db.Sensors.Add(olderSensor);
            var siblingSensor = new SensorEntity()
            {
                Id = Guid.NewGuid(),
                Created = DateTime.Now,
                OlderSibling = olderSensor,
                Enabled = true,
                Name = $"Younger Sibling of {olderSensor.Name}",
                Parent = host,
                Type = SensorType.VALUECHECK,
                Interval = 60,
                GracePeriod = 60,
                SecretWriteToken = ""
            };
            Db.Sensors.Add(siblingSensor);
            Db.SaveChanges();
            Assert.IsNotNull(siblingSensor.OlderSiblingId);
            Assert.AreEqual(siblingSensor.OlderSiblingId, siblingSensor.OlderSibling.Id);
        }
    }
}
