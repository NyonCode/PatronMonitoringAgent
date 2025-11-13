using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace PatronMonitoringAgent.Support
{
    public static class LogSerialize
    {
        /// <summary>
        /// Odstraní kompletní HTML dokument z logu.
        /// </summary>
        public static string RemoveFullHtmlDocument(string input)
        {
            if (string.IsNullOrEmpty(input))
                return input;

            return Regex.Replace(
                input,
                @"<!DOCTYPE html>\n<html lang=""en"">.*?</body>\n</html>",
                string.Empty,
                RegexOptions.Singleline | RegexOptions.IgnoreCase
            );
        }
    }
}
