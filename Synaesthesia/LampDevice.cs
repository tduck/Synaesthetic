using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Windows.Devices.Lights;
using Windows.System;

namespace Synaesthesia
{
    public readonly record struct LampPoint(Vector3 Position);

    // What the effects need to know about a device, whether it's real or on screen
    public interface ILampDevice
    {
        int LampCount { get; }
        Vector3 BoundingBox { get; }
        bool SupportsVirtualKeys { get; }
        LampPoint GetLampInfo(int index);
        int[] GetIndicesForKey(VirtualKey key);
    }

    public sealed class HardwareLampDevice(LampArray lampArray) : ILampDevice
    {
        public LampArray LampArray { get; } = lampArray;
        public int LampCount => LampArray.LampCount;
        public Vector3 BoundingBox => LampArray.BoundingBox;
        public bool SupportsVirtualKeys => LampArray.SupportsVirtualKeys;
        public LampPoint GetLampInfo(int index) => new(LampArray.GetLampInfo(index).Position);
        public int[] GetIndicesForKey(VirtualKey key) => LampArray.GetIndicesForKey(key);
    }

    // A device loaded from the lamp data captured in LampArrayData
    public sealed class VirtualLampDevice : ILampDevice
    {
        private sealed record KeyData(int code);
        private sealed record LampData(int index, float x, float y, float z, List<KeyData> keys);
        private sealed record BoxData(float x, float y, float z);
        private sealed record DeviceData(string name, BoxData boundingBox, bool supportsVirtualKeys, List<LampData> lamps);

        private readonly DeviceData m_data;
        private readonly LampData[] m_lamps;

        private VirtualLampDevice(DeviceData data)
        {
            m_data = data;
            m_lamps = data.lamps.OrderBy(lamp => lamp.index).ToArray();
        }

        public static VirtualLampDevice Load(string path) =>
            new(JsonSerializer.Deserialize<List<DeviceData>>(File.ReadAllText(path))[0]);

        public string Name => m_data.name;
        public int LampCount => m_lamps.Length;
        public Vector3 BoundingBox => new(m_data.boundingBox.x, m_data.boundingBox.y, m_data.boundingBox.z);
        public bool SupportsVirtualKeys => m_data.supportsVirtualKeys;
        public LampPoint GetLampInfo(int index) => new(new Vector3(m_lamps[index].x, m_lamps[index].y, m_lamps[index].z));

        public int[] GetIndicesForKey(VirtualKey key) =>
            m_lamps.Where(lamp => lamp.keys.Any(k => k.code == (int)key)).Select(lamp => lamp.index).ToArray();
    }
}
