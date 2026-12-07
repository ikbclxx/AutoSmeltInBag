using BepInEx;
using HarmonyLib;

namespace AutoSmeltInBag
{
    [BepInPlugin(PluginInfo.PLUGIN_GUID, PluginInfo.PLUGIN_NAME, PluginInfo.PLUGIN_VERSION)]
    public sealed class AutoSmeltPlugin : BaseUnityPlugin
    {
        public static AutoSmeltPlugin Instance { get; private set; }

        public AutoSmeltConfig PluginConfig { get; private set; }
        public SmeltRecipeCatalog Catalog { get; private set; }
        public SmeltTelemetry Telemetry { get; private set; }
        public AutoSmeltEngine Engine { get; private set; }
        public AutoSmeltInventoryBar InventoryBar { get; private set; }
        public AutoSmeltDebugPanel DebugPanel { get; private set; }

        private Harmony _harmony;

        private void Awake()
        {
            Instance = this;

            PluginConfig = new AutoSmeltConfig(Config);
            Catalog = new SmeltRecipeCatalog();
            Telemetry = new SmeltTelemetry(Logger, () => PluginConfig.EchoLogsToConsole.Value);
            Engine = new AutoSmeltEngine(PluginConfig, Catalog, Telemetry, Logger);
            InventoryBar = new AutoSmeltInventoryBar(Engine, Logger);
            DebugPanel = new AutoSmeltDebugPanel(Engine);

            _harmony = new Harmony(PluginInfo.PLUGIN_GUID);
            _harmony.PatchAll(typeof(AutoSmeltPatches));

            // If LDB was already preloaded before plugin Awake (e.g., hot reload), build catalog immediately
            Engine.EnsureCatalogInitialized();

            Logger.LogInfo(
                $"{PluginInfo.PLUGIN_NAME} v{PluginInfo.PLUGIN_VERSION} initialized. " +
                "Open Inventory (E) to use the embedded Portable Smelter bar.");
        }

        private void Update()
        {
            DebugPanel?.OnUpdate();
        }

        private void OnGUI()
        {
            DebugPanel?.OnGUI();
        }

        private void OnDestroy()
        {
            InventoryBar?.Destroy();
            _harmony?.UnpatchSelf();
            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
        }
    }
}
