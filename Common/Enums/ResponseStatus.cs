using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using System.Runtime.Serialization;

namespace PatronMonitoringAgent.Common.Enums
{
    [JsonConverter(typeof(StringEnumConverter))]
    public enum ResponseStatus
    {
        [EnumMember(Value = "success")]
        Success,

        [EnumMember(Value = "error")]
        Error,

        [EnumMember(Value = "unauthorized")]
        Unauthorized,

        [EnumMember(Value = "not_found")]
        NotFound,

        [EnumMember(Value = "rate_limited")]
        RateLimited
    }
}
