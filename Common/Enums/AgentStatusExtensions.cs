using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Threading.Tasks;

namespace PatronMonitoringAgent.Common.Enums
{
    public static class AgentStatusExtensions
    {
        public static string ToApiString(this AgentStatus status)
        {
            var field = status.GetType().GetField(status.ToString());
            var attr = field.GetCustomAttribute<EnumMemberAttribute>();
            return attr?.Value ?? status.ToString().ToLowerInvariant();
        }

        public static AgentStatus FromApiString(string value)
        {
            foreach (var field in typeof(AgentStatus).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var attr = field.GetCustomAttribute<EnumMemberAttribute>();
                if (attr != null && attr.Value.Equals(value, StringComparison.OrdinalIgnoreCase))
                    return (AgentStatus)field.GetValue(null);
            }

            throw new ArgumentException($"Invalid AgentStatus: '{value}'");
        }
    }
}
