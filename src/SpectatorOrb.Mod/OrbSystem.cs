using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace SpectatorOrb.Mod
{
    public class OrbSystem : ModSystem
    {
        public const string ConfigFile = "spectatororb.json";
        public OrbServer Server { get; private set; }
        public OrbClient Client { get; private set; }

        public override void Start(ICoreAPI api)
        {
            api.Network.RegisterChannel("spectatororb")
                .RegisterMessageType<OrbStateMsg>()
                .RegisterMessageType<OrbFollowMsg>()
                .RegisterMessageType<OverlayMsg>()
                .RegisterMessageType<OrbClickMsg>();
        }

        public override void StartServerSide(ICoreServerAPI sapi)
        {
            OrbConfig cfg;
            try { cfg = sapi.LoadModConfig<OrbConfig>(ConfigFile); }
            catch (System.Exception e)
            {
                sapi.Logger.Error("[spectatororb] {0} is broken, using defaults: {1}", ConfigFile, e.Message);
                cfg = null;
            }
            cfg ??= new OrbConfig();
            cfg.Kinds ??= OrbConfig.DefaultKinds();
            sapi.StoreModConfig(cfg, ConfigFile);
            Server = new OrbServer(sapi, cfg, sapi.Network.GetChannel("spectatororb"));
        }

        public override void StartClientSide(ICoreClientAPI capi)
        {
            Client = new OrbClient(capi, capi.Network.GetChannel("spectatororb"));
            capi.ModLoader.GetModSystem<Vintagestory.GameContent.WorldMapManager>()?.RegisterMapLayer<OrbMapLayer>("spectatororb", 0.95);
        }
    }
}
