using System.Runtime.InteropServices;
using System.Text;
using Aeris.Core.Models;

namespace Aeris.Windows.Interop;

public sealed record BluetoothPnpDeviceInfo(
    string InstanceId,
    string FriendlyName,
    string BluetoothAddress,
    Guid ContainerId,
    ushort? VendorId,
    ushort? ProductId,
    int? BatteryPercent,
    bool IsConnected);

/// <summary>
/// Reads Bluetooth hardware metadata (VID, PID, MAC, ContainerId, HFP battery)
/// directly via Windows CfgMgr32 PnP APIs without requiring administrator rights.
/// </summary>
public static class CfgMgr32BluetoothReader
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    private const uint CR_SUCCESS = 0;
    private const uint CM_GETIDLIST_FILTER_CLASS = 0x00000200;
    private const uint CM_LOCATE_DEVNODE_NORMAL = 0;

    private const uint DEVPROP_TYPE_BYTE = 0x00000003;
    private const uint DEVPROP_TYPE_UINT16 = 0x00000005;
    private const uint DEVPROP_TYPE_UINT32 = 0x00000007;
    private const uint DEVPROP_TYPE_UINT64 = 0x00000009;
    private const uint DEVPROP_TYPE_GUID = 0x0000000D;
    private const uint DEVPROP_TYPE_BOOLEAN = 0x00000011;
    private const uint DEVPROP_TYPE_STRING = 0x00000012;

    // {e0cbf06c-cd8b-4647-bb8a-263b43f0f974} = Bluetooth device class GUID
    private const string BluetoothClassGuid = "{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}";

    private static readonly DEVPROPKEY PKEY_Device_FriendlyName = new()
    {
        fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
        pid = 14
    };

    private static readonly DEVPROPKEY PKEY_Device_ContainerId = new()
    {
        fmtid = new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"),
        pid = 2
    };

    private static readonly DEVPROPKEY PKEY_Bluetooth_DeviceAddress = new()
    {
        fmtid = new Guid("2bd67d8b-8beb-48d5-87e0-6cda3428040a"),
        pid = 1
    };

    private static readonly DEVPROPKEY PKEY_Bluetooth_DeviceVID = new()
    {
        fmtid = new Guid("2bd67d8b-8beb-48d5-87e0-6cda3428040a"),
        pid = 7
    };

    private static readonly DEVPROPKEY PKEY_Bluetooth_DevicePID = new()
    {
        fmtid = new Guid("2bd67d8b-8beb-48d5-87e0-6cda3428040a"),
        pid = 8
    };

    private static readonly DEVPROPKEY PKEY_Device_IsConnected = new()
    {
        fmtid = new Guid("83da6326-97a6-4088-9453-a1923f573b29"),
        pid = 15
    };

    private static readonly DEVPROPKEY PKEY_Bluetooth_Battery = new()
    {
        fmtid = new Guid("104ea319-6ee2-4701-bd47-8ddbf425bbe5"),
        pid = 2
    };

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint pulLen, string? pszFilter, uint ulFlags);

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_ListW(string? pszFilter, char[] buffer, uint bufferLen, uint ulFlags);

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_PropertyW(
        uint dnDevInst,
        ref DEVPROPKEY propertyKey,
        out uint propertyType,
        byte[]? propertyBuffer,
        ref uint propertyBufferSize,
        uint ulFlags);

    public static IReadOnlyList<BluetoothPnpDeviceInfo> EnumerateAppleAudioDevices()
    {
        var byAddress = new Dictionary<string, BluetoothPnpDeviceInfo>(StringComparer.OrdinalIgnoreCase);

        if (CM_Get_Device_ID_List_SizeW(out uint len, BluetoothClassGuid, CM_GETIDLIST_FILTER_CLASS) != CR_SUCCESS || len == 0)
            return [];

        var buffer = new char[len];
        if (CM_Get_Device_ID_ListW(BluetoothClassGuid, buffer, len, CM_GETIDLIST_FILTER_CLASS) != CR_SUCCESS)
            return [];

        var multiSz = new string(buffer);
        string[] instanceIds = multiSz.Split('\0', StringSplitOptions.RemoveEmptyEntries);

        foreach (string id in instanceIds)
        {
            if (CM_Locate_DevNodeW(out uint devInst, id, CM_LOCATE_DEVNODE_NORMAL) != CR_SUCCESS)
                continue;

            ushort? vid = ReadUInt16(devInst, PKEY_Bluetooth_DeviceVID);
            if (vid != AirPodsModelCatalog.AppleVendorId)
                continue;

            ushort? pid = ReadUInt16(devInst, PKEY_Bluetooth_DevicePID);
            string? address = ReadString(devInst, PKEY_Bluetooth_DeviceAddress);
            if (string.IsNullOrWhiteSpace(address))
                continue;

            string? friendly = ReadString(devInst, PKEY_Device_FriendlyName);
            Guid containerId = ReadGuid(devInst, PKEY_Device_ContainerId);
            bool isConnected = ReadBool(devInst, PKEY_Device_IsConnected) ?? false;
            int? battery = ReadBattery(devInst, PKEY_Bluetooth_Battery);

            // Prefer primary BTHENUM\DEV_ node over child service nodes (Avrcp/SDP)
            bool isPrimary = id.StartsWith(@"BTHENUM\DEV_", StringComparison.OrdinalIgnoreCase);

            if (!byAddress.TryGetValue(address, out var existing))
            {
                byAddress[address] = new BluetoothPnpDeviceInfo(
                    id,
                    friendly ?? "AirPods",
                    address.ToUpperInvariant(),
                    containerId,
                    vid,
                    pid,
                    battery,
                    isConnected);
            }
            else
            {
                byAddress[address] = existing with
                {
                    InstanceId = isPrimary ? id : existing.InstanceId,
                    FriendlyName = (isPrimary && !string.IsNullOrWhiteSpace(friendly)) ? friendly! : existing.FriendlyName,
                    ContainerId = containerId != Guid.Empty ? containerId : existing.ContainerId,
                    ProductId = pid ?? existing.ProductId,
                    BatteryPercent = battery ?? existing.BatteryPercent,
                    // Never OR stale child-node PKEY_Device_IsConnected flags; only take primary node hint
                    IsConnected = isPrimary ? isConnected : existing.IsConnected
                };
            }
        }

        // Also scan for HFP battery on any System/Audio nodes sharing the same ContainerId if missing
        var list = byAddress.Values.ToList();
        return list;
    }

    private static byte[]? ReadRaw(uint devInst, DEVPROPKEY key, out uint propType)
    {
        propType = 0;
        uint size = 0;
        CM_Get_DevNode_PropertyW(devInst, ref key, out propType, null, ref size, 0);
        if (size == 0 || size > 4096)
            return null;

        var buf = new byte[size];
        if (CM_Get_DevNode_PropertyW(devInst, ref key, out propType, buf, ref size, 0) != CR_SUCCESS)
            return null;

        return buf;
    }

    private static string? ReadString(uint devInst, DEVPROPKEY key)
    {
        var raw = ReadRaw(devInst, key, out uint type);
        if (raw is null) return null;

        if (type == DEVPROP_TYPE_STRING)
            return Encoding.Unicode.GetString(raw).TrimEnd('\0');

        if (type == DEVPROP_TYPE_UINT64 && raw.Length >= 8)
            return BitConverter.ToUInt64(raw, 0).ToString("X12");

        return null;
    }

    private static ushort? ReadUInt16(uint devInst, DEVPROPKEY key)
    {
        var raw = ReadRaw(devInst, key, out uint type);
        if (raw is null) return null;

        if (type == DEVPROP_TYPE_UINT16 && raw.Length >= 2)
            return BitConverter.ToUInt16(raw, 0);
        if (type == DEVPROP_TYPE_UINT32 && raw.Length >= 4)
            return (ushort)BitConverter.ToUInt32(raw, 0);

        return null;
    }

    private static Guid ReadGuid(uint devInst, DEVPROPKEY key)
    {
        var raw = ReadRaw(devInst, key, out uint type);
        if (raw is null || type != DEVPROP_TYPE_GUID || raw.Length < 16)
            return Guid.Empty;
        return new Guid(raw.AsSpan(0, 16));
    }

    private static bool? ReadBool(uint devInst, DEVPROPKEY key)
    {
        var raw = ReadRaw(devInst, key, out uint type);
        if (raw is null || raw.Length < 1) return null;
        if (type == DEVPROP_TYPE_BOOLEAN)
            return raw[0] != 0;
        return null;
    }

    private static int? ReadBattery(uint devInst, DEVPROPKEY key)
    {
        var raw = ReadRaw(devInst, key, out uint type);
        if (raw is null || raw.Length < 1) return null;
        if (type == DEVPROP_TYPE_BYTE)
            return raw[0] <= 100 ? raw[0] : null;
        if (type == DEVPROP_TYPE_UINT32 && raw.Length >= 4)
        {
            uint val = BitConverter.ToUInt32(raw, 0);
            return val <= 100 ? (int)val : null;
        }
        return null;
    }
}
