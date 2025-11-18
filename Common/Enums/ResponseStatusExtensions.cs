using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Threading.Tasks;

namespace PatronMonitoringAgent.Common.Enums
{
    public static class ResponseStatusExtensions
    {
        /// <summary>
        /// Converts the ResponseStatus enum value to its corresponding API string representation.
        /// </summary>
        public static string ToApiString(this ResponseStatus status)
        {
            var field = typeof(ResponseStatus).GetField(status.ToString());
            var attr = field.GetCustomAttribute<EnumMemberAttribute>();
            return attr?.Value ?? status.ToString().ToLowerInvariant();
        }

        /// <summary>
        /// Parses the API string representation to its corresponding ResponseStatus enum value.
        /// </summary>
        public static ResponseStatus FromApiString(string value)
        {
            foreach (var field in typeof(ResponseStatus).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var attr = field.GetCustomAttribute<EnumMemberAttribute>();
                if (attr != null && attr.Value.Equals(value, StringComparison.OrdinalIgnoreCase))
                {
                    return (ResponseStatus)field.GetValue(null);
                }
            }

            throw new ArgumentException($"Invalid ResponseStatus value: '{value}'");
        }

        /// <summary>
        /// Tries to parse the API string representation to its corresponding ResponseStatus enum value.
        /// </summary>
        public static bool TryParse(string value, out ResponseStatus status)
        {
            try
            {
                status = FromApiString(value);
                return true;
            }
            catch
            {
                status = default;
                return false;
            }
        }

        // --- Predicate methods ---
        public static bool IsSuccess(this ResponseStatus status) => status == ResponseStatus.Success;

        public static bool IsError(this ResponseStatus status) => status == ResponseStatus.Error;

        public static bool IsUnauthorized(this ResponseStatus status) => status == ResponseStatus.Unauthorized;

        public static bool IsNotFound(this ResponseStatus status) => status == ResponseStatus.NotFound;

        public static bool IsRateLimited(this ResponseStatus status) => status == ResponseStatus.RateLimited;
    }
}
