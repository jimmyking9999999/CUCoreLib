using System;
using System.Collections.Generic;
using CUCoreLib.ContentReload;
using CUCoreLib.Data;
using CUCoreLib.Helpers;

namespace CUCoreLib.Registries
{
    public static class WoundViewRegistry
    {
        private static readonly List<Func<Limb, WoundViewIconDefinition>> Contributors =
            new List<Func<Limb, WoundViewIconDefinition>>();

        private static readonly HashSet<Func<Limb, WoundViewIconDefinition>> WarnedContributors =
            new HashSet<Func<Limb, WoundViewIconDefinition>>();

        public static void RegisterLimbIcon(Func<Limb, WoundViewIconDefinition> buildIcon)
        {
            ContentReloadSession.AssertNotActive("WoundViewRegistry.RegisterLimbIcon()",
                "Wound view icon registration is excluded from strict content reload.");

            if (buildIcon == null)
            {
                CUCoreLibPlugin.Log?.LogWarning("Ignored wound view icon registration because the contributor was null.");
                return;
            }

            Contributors.Add(buildIcon);
        }

        public static void RegisterLimbIcon<TStatus>(Func<Limb, TStatus, WoundViewIconDefinition> buildIcon)
            where TStatus : LimbStatus, new()
        {
            if (buildIcon == null)
            {
                RegisterLimbIcon((Func<Limb, WoundViewIconDefinition>)null);
                return;
            }


            RegisterLimbIcon(limb => limb.TryGetStatus<TStatus>(out var status) ? buildIcon(limb, status) : null);
        }

        internal static bool HasContributors => Contributors.Count > 0;

        internal static void Build(Limb limb, List<WoundViewIconDefinition> results)
        {
            results.Clear();
            foreach (var contributor in Contributors)
            {
                WoundViewIconDefinition icon;
                try
                {
                    icon = contributor(limb);
                }
                catch (Exception ex)
                {
                    if (WarnedContributors.Add(contributor))
                        CUCoreLibPlugin.Log?.LogError("Woundview icon contributor threw.\n" + ex);
                    continue;
                }

                if (icon != null && icon.Icon != null) results.Add(icon);
            }
        }
    }
}
