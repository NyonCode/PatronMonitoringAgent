using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using System.Runtime.Serialization;

namespace PatronMonitoringAgent.Common.Enums
{
    [JsonConverter(typeof(StringEnumConverter))]
    public enum AgentStatus
    {
        [EnumMember(Value = "online")]
        Online,

        [EnumMember(Value = "offline")]
        Offline,

        [EnumMember(Value = "shutdown")]
        Shutdown
    }
}