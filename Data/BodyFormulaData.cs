using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace CUCoreLib.Data
{
    [StatusOptions(Key = "cucorelib.bodyFormulaData", SaveEnabled = true)]
    internal sealed class BodyFormulaData : BodyStatus
    {
        internal static readonly BodyFormulaData Empty = new BodyFormulaData();

        public Dictionary<string, float> BloodPressure = new Dictionary<string, float>();
        public Dictionary<string, float> HeartRate = new Dictionary<string, float>();
        public Dictionary<string, float> RespiratoryRate = new Dictionary<string, float>();
        public Dictionary<string, float> MaxEncumberance = new Dictionary<string, float>();
        public Dictionary<string, float> TotalEncumberance = new Dictionary<string, float>();
        public Dictionary<string, float> Immunity = new Dictionary<string, float>();
        public Dictionary<string, float> MaxSpeed = new Dictionary<string, float>();
        public Dictionary<string, float> JumpSpeed = new Dictionary<string, float>();
        public Dictionary<string, float> AveragePain = new Dictionary<string, float>();

        [JsonIgnore]
        public bool HasAnyFormulaEdits =>
            HasContributions(BloodPressure) ||
            HasContributions(HeartRate) ||
            HasContributions(RespiratoryRate) ||
            HasContributions(MaxEncumberance) ||
            HasContributions(TotalEncumberance) ||
            HasContributions(Immunity) ||
            HasContributions(MaxSpeed) ||
            HasContributions(JumpSpeed) ||
            HasContributions(AveragePain);

        internal static float Sum(Dictionary<string, float> contributions)
        {
            if (contributions == null || contributions.Count == 0)
            {
                return 0f;
            }

            var sum = 0f;
            foreach (var value in contributions.Values) sum += value;
            return sum;
        }

        private static bool HasContributions(Dictionary<string, float> contributions)
        {
            return contributions != null && contributions.Values.Any(value => value != 0f);
        }
    }
}
