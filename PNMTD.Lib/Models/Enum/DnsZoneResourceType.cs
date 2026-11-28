namespace PNMTD.Lib.Models.Enum
{
    public enum DnsZoneResourceType
    {
        A = 0,
        AAAA = 10,
        CNAME = 20,
        TXT = 30, 
        MX = 40, 
        NS = 100,
        SOA = 50,
        PTR = 60,
        SRV = 70,

        /// <summary>Certification authority authorization, new in the record editor (docs/fix-run1-plan.md §10.5).</summary>
        CAA = 80,
    }
}
