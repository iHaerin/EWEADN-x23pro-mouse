using System.Threading.Tasks;

namespace X23Studio.Native
{
    public interface IAdvancedHidController : IExtendedHidController
    {
        Task<ApplyResult> ApplySensorAsync(bool angleSnapping, bool motionSync, bool rippleControl);
    }
}
