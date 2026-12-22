using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace PingTool
{
    // The Wi-Fi connection as Windows (the WLAN AutoConfig service) gives it: the name of the network (SSID), the access point (BSSID) and the
    // signal quality, 0 to 100. NetworkWatch only sees a card's address and gateway: a move to another access point of the same network, or a
    // signal that fades until the pings are lost, changes neither. Quality is Windows' own scale (about 0 = -100 dBm, 100 = -50 dBm).
    internal sealed record WifiState(string Ssid, string Bssid, int Quality);

    // What one reading found. State = null: not connected to a Wi-Fi network (or no Wi-Fi on this PC). Unavailable = why nothing could be
    // read, when that is worth saying; a PC without the Wi-Fi service says nothing (that is not a fault).
    internal sealed record WifiReading(WifiState? State, string? Unavailable = null, WifiNeighbors? Neighbors = null);

    // The other access points the card hears on the channel of the one it is connected to (from the last scan of Windows). Their names are not
    // read. Strong = a quality of 50 % or more: those share the air with this PC, and each one takes its turn.
    internal sealed record WifiNeighbors(int FrequencyMhz, int Heard, int SameChannel, int SameChannelStrong)
    {
        public const int StrongAt = 50;
        public const int CrowdedAt = 3;   // from NetworkAnalyzer: three strong neighbours on the channel make it crowded

        public bool Crowded => SameChannelStrong >= CrowdedAt;

        // "channel 6 (2.4 GHz)"
        public string Channel() => FrequencyMhz switch
        {
            2484 => Loc.T("wf.channel", 14, Loc.T("wf.ghz24")),
            < 2500 => Loc.T("wf.channel", (FrequencyMhz - 2407) / 5, Loc.T("wf.ghz24")),
            < 5935 => Loc.T("wf.channel", (FrequencyMhz - 5000) / 5, "5 GHz"),
            _ => Loc.T("wf.channel", (FrequencyMhz - 5950) / 5, "6 GHz"),
        };

        public string Describe() => SameChannel == 0 ? Loc.T("wf.neighbors.alone", Channel(), Heard)
            : Loc.T(Crowded ? "wf.neighbors.crowded" : "wf.neighbors", Channel(), SameChannel, SameChannelStrong, Heard, StrongAt);
    }

    internal static class WifiWatch
    {
        // A signal under 25 % is called weak, and it is back when it reaches 35 %: the gap keeps one that hovers at the limit from
        // writing a line at every reading.
        public const int WeakBelow = 25;
        public const int WeakRecovered = 35;

        // WLAN_CONNECTION_ATTRIBUTES (wlanapi.h), read by offset: isState (4 bytes), the connection mode (4), the profile name (256 UTF-16
        // characters), then WLAN_ASSOCIATION_ATTRIBUTES: the SSID (a length and 32 bytes), the BSS type, the BSSID (6 bytes), the PHY type
        // and index, the signal quality. The same on 32 and 64 bits (no pointer before them).
        private const int StateOffset = 0, SsidLengthOffset = 520, SsidOffset = 524, BssidOffset = 560, QualityOffset = 576, MinSize = 580;
        private const int InterfaceConnected = 1;   // wlan_interface_state_connected
        private const int OpcodeCurrentConnection = 7;   // wlan_intf_opcode_current_connection
        private const int InterfaceListHeader = 8, InterfaceInfoSize = 532, InterfaceStateOffset = 528;   // WLAN_INTERFACE_INFO: GUID, 256 characters, state
        private const int ServiceDoesNotExist = 1060, ServiceNotActive = 1062;   // no Wi-Fi service on this PC: nothing to say
        private const int InvalidState = 5023;   // the card was disconnected between the list and the question: it is not connected
        private const int AccessDenied = 5;   // Windows 11 24H2 and later: the access to the location is off, and the name of the network tells the location

        // The connection of one interface as WLAN_CONNECTION_ATTRIBUTES gives it; null when it is not connected or the data is too short to be one.
        internal static WifiState? ParseConnection(ReadOnlySpan<byte> data)
        {
            if (data.Length < MinSize) return null;
            if (BinaryPrimitives.ReadInt32LittleEndian(data[StateOffset..]) != InterfaceConnected) return null;

            int length = BinaryPrimitives.ReadInt32LittleEndian(data[SsidLengthOffset..]);
            if (length < 0 || length > 32) return null;

            string ssid = Clean(Encoding.UTF8.GetString(data.Slice(SsidOffset, length)));
            string bssid = string.Join(":", data.Slice(BssidOffset, 6).ToArray().Select(b => b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));
            int quality = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(data[QualityOffset..]), 0, 100);
            return new WifiState(ssid, bssid, quality);
        }

        // WLAN_BSS_LIST: its total size and the number of entries, then the WLAN_BSS_ENTRY of 360 bytes each, read by offset: the BSSID at 40,
        // the link quality at 60, the centre frequency in kHz at 92, where its information elements start (from the entry) at 352 and their
        // size at 356. No pointer in them: the same on 32 and 64 bits. Each entry must point at its elements inside the list, or the layout is
        // not the one expected and nothing is said rather than a wrong count.
        private const int BssListHeader = 8, BssEntrySize = 360, BssBssidOffset = 40, BssQualityOffset = 60, BssFrequencyOffset = 92, BssIeOffset = 352, BssIeSize = 356;

        // null when the list cannot be read as one, or the access point of the connection is not in it (no frequency to compare with).
        internal static WifiNeighbors? ParseBssList(ReadOnlySpan<byte> data, string connectedBssid)
        {
            if (data.Length < BssListHeader) return null;
            long total = BinaryPrimitives.ReadUInt32LittleEndian(data);
            long count = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            if (count > 1000 || total > data.Length || BssListHeader + count * BssEntrySize > total) return null;

            var heard = new List<(string Bssid, int Quality, int Mhz)>();
            for (int i = 0; i < count; i++)
            {
                int at = BssListHeader + i * BssEntrySize;
                var entry = data.Slice(at, BssEntrySize);
                long ieOffset = BinaryPrimitives.ReadUInt32LittleEndian(entry[BssIeOffset..]), ieSize = BinaryPrimitives.ReadUInt32LittleEndian(entry[BssIeSize..]);
                if (ieOffset < BssEntrySize || at + ieOffset + ieSize > total) return null;
                int quality = (int)BinaryPrimitives.ReadUInt32LittleEndian(entry[BssQualityOffset..]);
                int mhz = (int)(BinaryPrimitives.ReadUInt32LittleEndian(entry[BssFrequencyOffset..]) / 1000);
                if (quality > 100 || mhz is < 2400 or > 7200) return null;
                heard.Add((string.Join(":", entry.Slice(BssBssidOffset, 6).ToArray().Select(b => b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture))), quality, mhz));
            }

            if (heard.FirstOrDefault(h => h.Bssid == connectedBssid) is not { Bssid: not null } own) return null;
            var others = heard.Where(h => h.Bssid != connectedBssid).ToList();
            var same = others.Where(h => h.Mhz == own.Mhz).ToList();
            return new WifiNeighbors(own.Mhz, others.Count, same.Count, same.Count(h => h.Quality >= WifiNeighbors.StrongAt));
        }

        // A name goes into a sentence between quotes: its own quotes and control characters are written as ' and ?; a network that hides its
        // name has none to show.
        private static string Clean(string ssid)
        {
            var text = new StringBuilder();
            foreach (char c in ssid) text.Append(c == '"' ? '\'' : char.IsControl(c) ? '?' : c);
            return text.Length == 0 ? Loc.T("wf.hidden") : text.ToString();
        }

        // Reads the connection now. Never throws: Windows without the Wi-Fi component, a service that is stopped, an adapter that goes away
        // in the middle of the reading are all "nothing to read" (and said once when it is not the usual absence of Wi-Fi).
        public static WifiReading Read()
        {
            IntPtr handle = IntPtr.Zero;
            int refused = 0;   // why a connected card could not be read
            try
            {
                int result = Native.WlanOpenHandle(2, IntPtr.Zero, out _, out handle);
                if (result is ServiceDoesNotExist or ServiceNotActive) return new WifiReading(null);
                if (result != 0) return Unavailable(result);

                result = Native.WlanEnumInterfaces(handle, IntPtr.Zero, out IntPtr list);
                if (result != 0) return Unavailable(result);
                try
                {
                    int count = Marshal.ReadInt32(list, 0);
                    for (int i = 0; i < count && i < 16; i++)
                    {
                        IntPtr item = IntPtr.Add(list, InterfaceListHeader + i * InterfaceInfoSize);
                        if (Marshal.ReadInt32(item, InterfaceStateOffset) != InterfaceConnected) continue;

                        var guid = Marshal.PtrToStructure<Guid>(item);
                        result = Native.WlanQueryInterface(handle, ref guid, OpcodeCurrentConnection, IntPtr.Zero, out int size, out IntPtr data, IntPtr.Zero);
                        if (result != 0)
                        {
                            if (result != InvalidState) refused = result;
                            continue;
                        }

                        try
                        {
                            var bytes = new byte[Math.Clamp(size, 0, 4096)];
                            Marshal.Copy(data, bytes, 0, bytes.Length);
                            if (ParseConnection(bytes) is { } state) return new WifiReading(state, Neighbors: Neighbors(handle, guid, state.Bssid));
                        }
                        finally
                        {
                            Native.WlanFreeMemory(data);
                        }
                    }
                }
                finally
                {
                    Native.WlanFreeMemory(list);
                }

                // A card that IS connected and that Windows would not let us read is not "no Wi-Fi".
                return refused != 0 ? Unavailable(refused) : new WifiReading(null);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException or ArgumentException or OverflowException)
            {
                return new WifiReading(null);   // no Wi-Fi component in this Windows: the same as no Wi-Fi
            }
            finally
            {
                if (handle != IntPtr.Zero) _ = Native.WlanCloseHandle(handle, IntPtr.Zero);   // nothing to do about a close that fails
            }
        }

        // The access points of the last scan of this interface; null when Windows gives none (a neighbour is a hint, never worth a failure).
        private static WifiNeighbors? Neighbors(IntPtr handle, Guid guid, string bssid)
        {
            const int AnyBssType = 3;   // dot11_BSS_type_any
            if (Native.WlanGetNetworkBssList(handle, ref guid, IntPtr.Zero, AnyBssType, false, IntPtr.Zero, out IntPtr list) != 0) return null;
            try
            {
                int total = Marshal.ReadInt32(list, 0);
                if (total is < BssListHeader or > 4 << 20) return null;
                var bytes = new byte[total];
                Marshal.Copy(list, bytes, 0, total);
                return ParseBssList(bytes, bssid);
            }
            finally
            {
                Native.WlanFreeMemory(list);
            }
        }

        // What --wifi-check shows: what PingTool reads of the Wi-Fi connection, in the form netsh gives it, so that a person can put the two side by side
        // (netsh wlan show interfaces: SSID, BSSID, Signal). The way to find out whether the offsets above are right on a real card.
        public static string Describe(WifiReading reading) =>
            reading.State is { } s
                ? Loc.T("ui.wifi.read", s.Ssid, s.Bssid, s.Quality) + (reading.Neighbors is { } n ? "\n" + n.Describe() : "")
                : reading.Unavailable ?? Loc.T("ui.wifi.none");

        internal static WifiReading Unavailable(int code) =>
            new(null, code == AccessDenied ? Loc.T("wf.denied") : Loc.T("wf.unread", code));

        private static class Native
        {
            [DllImport("wlanapi.dll")]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            internal static extern int WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr clientHandle);

            [DllImport("wlanapi.dll")]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            internal static extern int WlanCloseHandle(IntPtr clientHandle, IntPtr reserved);

            [DllImport("wlanapi.dll")]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            internal static extern int WlanEnumInterfaces(IntPtr clientHandle, IntPtr reserved, out IntPtr interfaceList);

            [DllImport("wlanapi.dll")]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            internal static extern int WlanQueryInterface(IntPtr clientHandle, ref Guid interfaceGuid, int opCode, IntPtr reserved, out int dataSize, out IntPtr data, IntPtr opcodeValueType);

            [DllImport("wlanapi.dll")]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            internal static extern void WlanFreeMemory(IntPtr memory);

            [DllImport("wlanapi.dll")]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            internal static extern int WlanGetNetworkBssList(IntPtr clientHandle, ref Guid interfaceGuid, IntPtr ssid, int bssType, [MarshalAs(UnmanagedType.Bool)] bool securityEnabled, IntPtr reserved, out IntPtr bssList);
        }
    }

    // Turns successive readings into the sentences of the network events: what changed, once. The first reading only sets the base. A reading
    // that could not be taken changes nothing (it is not "the Wi-Fi went away"), and is said once per run of failures.
    internal sealed class WifiTracker
    {
        private WifiState? last;
        private bool known, weak, unavailableSaid;

        public IReadOnlyList<string> Observe(WifiReading reading)
        {
            var said = new List<string>();
            if (reading.Unavailable is not null)
            {
                if (!unavailableSaid) said.Add(reading.Unavailable);
                unavailableSaid = true;
                return said;
            }

            unavailableSaid = false;
            var now = reading.State;
            if (!known)
            {
                known = true;
                last = now;
                weak = now is { Quality: < WifiWatch.WeakBelow };
                return said;
            }

            if (last is null && now is not null)
                said.Add(Loc.T("wf.connected", now.Ssid, now.Bssid, now.Quality));
            else if (last is not null && now is null)
                said.Add(Loc.T("wf.disconnected", last.Ssid));
            else if (last is not null && now is not null && last.Ssid != now.Ssid)
                said.Add(Loc.T("wf.moved", last.Ssid, now.Ssid, now.Bssid, now.Quality));
            else if (last is not null && now is not null && last.Bssid != now.Bssid)
                said.Add(Loc.T("wf.roamed", now.Ssid, last.Bssid, now.Bssid, last.Quality, now.Quality));

            if (now is null) weak = false;
            else if (!weak && now.Quality < WifiWatch.WeakBelow)
            {
                weak = true;
                said.Add(Loc.T("wf.weak", now.Quality, now.Ssid));
            }
            else if (weak && now.Quality >= WifiWatch.WeakRecovered)
            {
                weak = false;
                said.Add(Loc.T("wf.back", now.Quality, now.Ssid));
            }

            last = now;
            return said;
        }
    }
}
