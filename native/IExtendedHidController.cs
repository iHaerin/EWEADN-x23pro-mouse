using System.Threading.Tasks;

namespace X23Studio.Native
{
    public interface IExtendedHidController : IHidController
    {
        Task<ApplyResult> ApplyDpiAsync(int[] x, int[] y, int enabledMask, int stage);
        Task<ApplyResult> ApplyLightingAsync(string effect, int brightnessLevel, int speedLevel, int direction);
        Task<ApplyResult> ApplyMacroLibraryAsync(NativeMacroDefinition[] macros, bool acknowledgeFullReplacement);
    }
}
