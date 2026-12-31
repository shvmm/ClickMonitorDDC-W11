using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ClickMonitorDDCW11.Core
{
    /// <summary>
    /// Robust parser for VESA MCCS capabilities strings returned by DDC/CI
    /// (e.g. "(prot(monitor)type(LCD)model(LG ULTRAGEAR)cmds(...)vcp(02 04 10 12 14(01 05 08 0B) 16 18 1A 60(0F 11 12) 62 D6(01 04))mccs_ver(2.2))").
    /// Handles real-world firmware quirks such as missing outer parentheses, extra whitespace, or lowercase hex.
    /// </summary>
    public static class CapabilitiesParser
    {
        public static ParsedCapabilities Parse(string raw)
        {
            ParsedCapabilities result = new ParsedCapabilities();
            if (string.IsNullOrWhiteSpace(raw))
                return result;

            result.RawString = raw.Trim();
            result.Model = ExtractSection(raw, "model");
            result.MccsVersion = ExtractSection(raw, "mccs_ver");

            string vcpBody = ExtractSection(raw, "vcp");
            if (!string.IsNullOrWhiteSpace(vcpBody))
            {
                ParseVcpList(vcpBody, result.VcpFeatures);
            }

            return result;
        }

        private static string ExtractSection(string input, string key)
        {
            int idx = IndexOfKey(input, key);
            if (idx < 0) return string.Empty;

            int openParen = idx + key.Length;
            while (openParen < input.Length && char.IsWhiteSpace(input[openParen]))
                openParen++;

            if (openParen >= input.Length || input[openParen] != '(')
                return string.Empty;

            int depth = 0;
            int start = openParen + 1;
            for (int i = openParen; i < input.Length; i++)
            {
                if (input[i] == '(') depth++;
                else if (input[i] == ')')
                {
                    depth--;
                    if (depth == 0)
                        return input.Substring(start, i - start).Trim();
                }
            }

            // Truncated string fallback (common on cheap HDMI monitor firmware)
            return input.Substring(start).Trim();
        }

        private static int IndexOfKey(string input, string key)
        {
            int pos = 0;
            while (pos < input.Length)
            {
                int found = input.IndexOf(key, pos, StringComparison.OrdinalIgnoreCase);
                if (found < 0) return -1;

                bool validStart = (found == 0) || !char.IsLetterOrDigit(input[found - 1]) && input[found - 1] != '_';
                int after = found + key.Length;
                while (after < input.Length && char.IsWhiteSpace(input[after]))
                    after++;
                bool validEnd = (after < input.Length && input[after] == '(');

                if (validStart && validEnd)
                    return found;

                pos = found + 1;
            }
            return -1;
        }

        private static void ParseVcpList(string body, Dictionary<byte, List<uint>> target)
        {
            int i = 0;
            int len = body.Length;
            while (i < len)
            {
                while (i < len && (char.IsWhiteSpace(body[i]) || body[i] == ','))
                    i++;
                if (i >= len) break;

                // Read VCP code hex token
                int tokenStart = i;
                while (i < len && !char.IsWhiteSpace(body[i]) && body[i] != '(' && body[i] != ')' && body[i] != ',')
                    i++;

                string token = body.Substring(tokenStart, i - tokenStart).Trim();
                byte code;
                bool validCode = byte.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code);

                // Check for optional parenthesized allowed values list: e.g. 14(01 05 0B)
                while (i < len && char.IsWhiteSpace(body[i]))
                    i++;

                List<uint> allowed = new List<uint>();
                if (i < len && body[i] == '(')
                {
                    int depth = 0;
                    int valStart = i + 1;
                    int valEnd = len;
                    for (int j = i; j < len; j++)
                    {
                        if (body[j] == '(') depth++;
                        else if (body[j] == ')')
                        {
                            depth--;
                            if (depth == 0)
                            {
                                valEnd = j;
                                i = j + 1;
                                break;
                            }
                        }
                        if (j == len - 1)
                            i = len;
                    }

                    string valsRaw = body.Substring(valStart, Math.Max(0, valEnd - valStart));
                    string[] parts = valsRaw.Split(new char[] { ' ', '\t', '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int p = 0; p < parts.Length; p++)
                    {
                        uint val;
                        if (uint.TryParse(parts[p], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out val))
                        {
                            if (!allowed.Contains(val))
                                allowed.Add(val);
                        }
                    }
                }

                if (validCode)
                {
                    if (!target.ContainsKey(code))
                        target[code] = allowed;
                    else if (allowed.Count > 0)
                        target[code] = allowed;
                }
            }
        }
    }
}
