namespace PNMTD.Lib.Models.Poco
{
    public class EventEntityPoco
    {
        /// <summary>The last success code (docs/fix-run1-plan.md §3.1): see <see cref="StatusCodeRules"/>.</summary>
        public const int END_OF_SUCCESS_CODES = StatusCodeRules.SuccessMax;
        
        public Guid Id { get; set; }
        public Guid SensorId { get; set; }
        public int StatusCode { get; set; }
        public string? Message { get; set; }
        public string Source { get; set; }
        public DateTime Created { get; set; }
        public string SensorName { get; set; }
        public bool IsSuccess { get; set; }
        public string HostName { get; set; }
        public Guid HostId { get; set; }
    }
}
