// CertExam Studio v2.6.5.0 — virtual IPv4 network table, legacy CSV support, subnet/gateway validation.
// Ported from Alpha commit 2d3fa16.
// Simulation only: never sends ICMP packets, resolves live DNS, or accesses a real network.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ExamCreator_Eto.Forms
{
    internal sealed class VirtualNetworkHost
    {
        public string Hostname { get; set; } = "";
        public string IPv4 { get; set; } = "";
        public string Role { get; set; } = "";
        public bool Reachable { get; set; } = true;
        // Defaults retain compatibility with v2.6.5.0 profiles serialized before this refinement.
        public string SubnetMask { get; set; } = "255.255.255.0";
        public int PrefixLength { get; set; } = 24;
        public string DefaultGateway { get; set; } = "";
    }

    internal sealed class VirtualNetworkProfile
    {
        public List<VirtualNetworkHost> Hosts { get; set; } = new();
        public static string Template =>
            "Hostname,IPv4,SubnetMask,CIDR,DefaultGateway,Role,Reachable\r\n" +
            "router1.lab.local,192.168.10.1,255.255.255.0,/24,,Router,true\r\n" +
            "linux.lab.local,192.168.10.50,255.255.255.0,/24,192.168.10.1,Linux Server,true\r\n" +
            "web.lab.local,192.168.10.80,255.255.255.0,/24,192.168.10.1,Web Server,false\r\n";

        private static uint AsUInt(IPAddress ip)
        {
            var b = ip.GetAddressBytes();
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }
        private static string Dotted(uint value) => string.Join(".", new[] { (value >> 24) & 255, (value >> 16) & 255, (value >> 8) & 255, value & 255 });
        public static bool TryIPv4(string value, out IPAddress? address)
        {
            value = (value ?? "").Trim();
            if (IPAddress.TryParse(value, out var parsed) && parsed.AddressFamily == AddressFamily.InterNetwork && parsed.ToString() == value)
            { address = parsed; return true; }
            address = null; return false;
        }
        public static string MaskForPrefix(int prefix)
        {
            if (prefix < 0 || prefix > 32) throw new ArgumentOutOfRangeException(nameof(prefix));
            return Dotted(prefix == 0 ? 0u : uint.MaxValue << (32 - prefix));
        }
        public static bool TryParsePrefix(string text, out int prefix)
        {
            text = (text ?? "").Trim().TrimStart('/');
            return int.TryParse(text, out prefix) && prefix >= 0 && prefix <= 32;
        }
        public static bool TryMask(string mask, out int prefix)
        {
            prefix = -1;
            if (!TryIPv4(mask, out var ip) || ip == null) return false;
            uint bits = AsUInt(ip);
            for (int n = 0; n <= 32; n++)
                if (bits == (n == 0 ? 0u : uint.MaxValue << (32 - n))) { prefix = n; return true; }
            return false;
        }
        public static VirtualNetworkHost CreateHost(string hostname, string ip, string subnetMask, string cidr, string gateway, string role, bool reachable, int line = 0)
        {
            string at = line > 0 ? $"Line {line}: " : "";
            hostname = (hostname ?? "").Trim(); ip = (ip ?? "").Trim(); role = (role ?? "").Trim();
            gateway = (gateway ?? "").Trim(); subnetMask = (subnetMask ?? "").Trim(); cidr = (cidr ?? "").Trim();
            if (hostname.Length == 0 || hostname.Length > 253 || role.Length > 200 || hostname.Any(char.IsWhiteSpace))
                throw new InvalidDataException(at + "Invalid hostname or role.");
            if (!TryIPv4(ip, out _)) throw new InvalidDataException(at + "Invalid IPv4 address.");
            bool hasMask = subnetMask.Length > 0, hasCidr = cidr.Length > 0;
            int fromMask = 24, fromCidr = 24;
            if (hasMask && subnetMask.StartsWith('/'))
            { cidr = subnetMask; hasCidr = true; hasMask = false; }
            if (hasMask && !TryMask(subnetMask, out fromMask))
                throw new InvalidDataException(at + "Invalid or noncontiguous subnet mask.");
            if (hasCidr && !TryParsePrefix(cidr, out fromCidr))
                throw new InvalidDataException(at + "CIDR prefix must be /0 through /32.");
            if (hasMask && hasCidr && fromMask != fromCidr)
                throw new InvalidDataException(at + $"Subnet mask and CIDR do not match ({subnetMask} vs {cidr}).");
            int prefix = hasCidr ? fromCidr : hasMask ? fromMask : 24;
            if (gateway.Length > 0)
            {
                if (!TryIPv4(gateway, out _)) throw new InvalidDataException(at + "Invalid default gateway IPv4 address.");
                // A gateway outside the local subnet is a topology warning rather than a universal impossibility.
                // Rejecting it would incorrectly prohibit intentionally broken troubleshooting configurations.
            }
            return new VirtualNetworkHost { Hostname = hostname, IPv4 = ip, SubnetMask = MaskForPrefix(prefix), PrefixLength = prefix,
                DefaultGateway = gateway, Role = role, Reachable = reachable };
        }
        public static VirtualNetworkProfile ImportCsv(string path)
        {
            var rows = File.ReadAllLines(path, Encoding.UTF8);
            if (rows.Length == 0) throw new InvalidDataException("CSV header missing.");
            var header = ParseCsvLine(rows[0]).Select(x => x.Trim().TrimStart('\uFEFF')).ToList();
            bool old = header.SequenceEqual(new[] { "Hostname", "IPv4", "Role", "Reachable" }, StringComparer.OrdinalIgnoreCase);
            bool current = header.SequenceEqual(new[] { "Hostname", "IPv4", "SubnetMask", "CIDR", "DefaultGateway", "Role", "Reachable" }, StringComparer.OrdinalIgnoreCase);
            if (!old && !current) throw new InvalidDataException("Expected 7 columns: Hostname,IPv4,SubnetMask,CIDR,DefaultGateway,Role,Reachable; legacy 4-column CSV is also accepted.");
            var profile = new VirtualNetworkProfile();
            for (int i = 1; i < rows.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(rows[i])) continue;
                var c = ParseCsvLine(rows[i]);
                if (c.Count != header.Count) throw new InvalidDataException($"Line {i+1}: expected {header.Count} fields.");
                string reachability = old ? c[3] : c[6];
                if (!bool.TryParse(reachability.Trim(), out bool reachable)) throw new InvalidDataException($"Line {i+1}: Reachable must be true or false.");
                var host = old ? CreateHost(c[0], c[1], "", "", "", c[2], reachable, i+1)
                               : CreateHost(c[0], c[1], c[2], c[3], c[4], c[5], reachable, i+1);
                profile.Hosts.Add(host);
                if (profile.Hosts.Count > 500) throw new InvalidDataException("Maximum 500 hosts per profile.");
            }
            if (profile.Hosts.GroupBy(h => h.IPv4, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1) ||
                profile.Hosts.GroupBy(h => h.Hostname, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                throw new InvalidDataException("Duplicate hostname or IPv4 address in profile.");
            return profile;
        }
        private static List<string> ParseCsvLine(string line)
        {
            var cells = new List<string>(); var b = new StringBuilder(); bool quoted = false;
            for (int i=0; i<line.Length; i++)
            {
                char c=line[i];
                if (c=='"') { if (quoted && i+1<line.Length && line[i+1]=='"') { b.Append('"'); i++; } else quoted=!quoted; }
                else if (c==',' && !quoted) { cells.Add(b.ToString()); b.Clear(); }
                else b.Append(c);
            }
            if (quoted) throw new InvalidDataException("Unterminated quoted CSV field.");
            cells.Add(b.ToString()); return cells;
        }
        // v2.6.5.0 ping-output and host-delete refinement.
        // This is simulated output: absent destinations are treated as unrouteable
        // unless explicitly defined in the profile. This is NOT live route discovery.
        public string? SimulatePing(string input, string profile)
        {
            var tokens = (input ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length != 2 || !tokens[0].Equals("ping", StringComparison.OrdinalIgnoreCase)) return null;
            string target = tokens[1];
            bool isIp = TryIPv4(target, out _);
            var host = Hosts.FirstOrDefault(h => string.Equals(h.IPv4, target, StringComparison.OrdinalIgnoreCase) ||
                                                  string.Equals(h.Hostname, target, StringComparison.OrdinalIgnoreCase));
            bool reachable = host?.Reachable == true;
            string address = host?.IPv4 ?? target;
            bool cisco = profile == "Cisco IOS";
            bool bash = profile == "Bash";
            if (cisco)
            {
                if (!isIp && host == null)
                    return $"% Unrecognized host or address: {target}";
                if (reachable)
                    return $"Type escape sequence to abort.\nSending 5, 100-byte ICMP Echos to {address}, timeout is 2 seconds:\n!!!!!\nSuccess rate is 100 percent (5/5), round-trip min/avg/max = 1/2/4 ms";
                if (host != null)
                    return $"Type escape sequence to abort.\nSending 5, 100-byte ICMP Echos to {address}, timeout is 2 seconds:\n.....\nSuccess rate is 0 percent (0/5)";
                return $"Type escape sequence to abort.\nSending 5, 100-byte ICMP Echos to {address}, timeout is 2 seconds:\nUUUUU\nSuccess rate is 0 percent (0/5)";
            }
            if (host == null && !isIp)
                return bash ? $"ping: {target}: Name or service not known" : $"Ping request could not find host {target}. Please check the name and try again.";
            if (bash)
            {
                if (host == null)
                    return $"PING {address} ({address}): 56 data bytes\nFrom simulated-router: Destination Host Unreachable\n1 packets transmitted, 0 received, 100% packet loss";
                return reachable
                    ? $"PING {host!.Hostname} ({address}): 56 data bytes\n64 bytes from {address}: icmp_seq=1 ttl=64 time=1.0 ms\n1 packets transmitted, 1 received, 0% packet loss"
                    : $"PING {host!.Hostname} ({address}): 56 data bytes\nRequest timeout for icmp_seq 1\n1 packets transmitted, 0 received, 100% packet loss";
            }
            if (host == null)
                return $"Pinging {address} with 32 bytes of data:\nReply from simulated gateway: Destination host unreachable.\nPackets: Sent = 1, Received = 0, Lost = 1 (100% loss)";
            return reachable
                ? $"Pinging {host!.Hostname} [{address}] with 32 bytes of data:\nReply from {address}: bytes=32 time<1ms TTL=64\nPackets: Sent = 1, Received = 1, Lost = 0 (0% loss)"
                : $"Pinging {host!.Hostname} [{address}] with 32 bytes of data:\nRequest timed out.\nPackets: Sent = 1, Received = 0, Lost = 1 (100% loss)";
        }

    }
}
