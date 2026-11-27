using System;
using System.Threading.Tasks;

namespace X23Studio.Native
{
    public interface IHidController : IDisposable
    {
        event Action<DeviceStatus> StatusChanged;
        event Action<string> ConnectionChanged;
        DeviceStatus Status { get; }
        bool Connected { get; }
        void Start();
        Task<ApplyResult> ApplyDpiAsync(int[] dpi, int stage);
        Task<ApplyResult> ApplyRateAsync(int rate);
        Task<ApplyResult> ApplyButtonsAsync(string[] actions);
        Task<ApplyResult> ApplyLightingAsync(string effect, int brightnessLevel, int speedLevel);
        Task<ApplyResult> ApplyDebounceAsync(int ms);
        Task<ApplyResult> ApplySleepAsync(int minutes, bool motionWakeup);
    }
}
