namespace CUCoreLib.Helpers
{
    public static class CUCoreUIMinigameExtensions
    {
        /// <summary>
        /// Build a CUCoreUI layout (target "minigame")
        /// I... don't know what else to say...
        /// </summary>
        public static CUCoreUIScreen CreateUIScreen(this CUCoreMinigameSession session, string json, object host = null)
        {
            if (session == null || session.Game == null || session.MinigameScreen == null) return null;
            var document = CUCoreUI.Parse(json);
            if (document == null) return null;

            var screen = CUCoreUI.BuildForHand(document, session.MinigameScreen, host);
            if (screen == null) return null;

            screen.Root.transform.SetSiblingIndex(0);
            if (session.Game.spawnedMiniGame != null && session.Game.spawnedMiniGame != screen.Root.transform)
                UnityEngine.Object.Destroy(session.Game.spawnedMiniGame.gameObject);
            session.Game.spawnedMiniGame = screen.Root.transform;
            return screen;
        }
    }
}
