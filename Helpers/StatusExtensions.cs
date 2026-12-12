using CUCoreLib.Data;
using CUCoreLib.Registries;

namespace CUCoreLib.Helpers
{
    public static class StatusExtensions
    {
        public static TStatus GetStatus<TStatus>(this Body body)
            where TStatus : BodyStatus, new()
        {
            return StatusRegistry.Get(body).Get<TStatus>();
        }

        public static TStatus GetStatus<TStatus>(this Limb limb)
            where TStatus : LimbStatus, new()
        {
            return StatusRegistry.Get(limb).Get<TStatus>();
        }

        public static bool TryGetStatus<TStatus>(this Limb limb, out TStatus status)
            where TStatus : LimbStatus
        {
            status = null;
            return limb != null && StatusRegistry.Get(limb).TryGet(out status);
        }

        internal static BodyFormulaData GetBodyFormulaData(this Body body)
        {
            return StatusRegistry.Get(body).Get<BodyFormulaData>();
        }

        internal static BodyFormulaData PeekBodyFormulaData(this Body body)
        {
            return StatusRegistry.TryGet(body, out BodyFormulaData data) ? data : BodyFormulaData.Empty;
        }
    }
}
