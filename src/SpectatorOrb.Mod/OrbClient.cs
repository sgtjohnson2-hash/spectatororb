using System;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;

namespace SpectatorOrb.Mod
{
    /// <summary>
    /// The client half: draws the glowing orb where spectators are (vanilla draws nothing for a spectator's body),
    /// and runs the follow camera by putting your own invisible body just above the target's head every frame.
    /// First person then looks from there; vanilla's third person (F5) orbits that point with your mouse.
    /// </summary>
    public partial class OrbClient : IRenderer
    {
        readonly ICoreClientAPI capi;
        readonly IClientNetworkChannel channel;
        public static OrbClient Current;
        public bool Active => active;
        bool active;
        int color = 0xF5D58A;
        float size = 0.45f;
        float speed = 2f;
        float boost = 3f;

        long followId;
        string followName;
        float followHeight;
        double missingFor;
        double sparkAccum;

        readonly SimpleParticleProperties core;
        readonly SimpleParticleProperties halo;

        public double RenderOrder => 0;
        public int RenderRange => 999;

        public OrbClient(ICoreClientAPI capi, IClientNetworkChannel channel)
        {
            this.capi = capi;
            channel.SetMessageHandler<OrbStateMsg>(OnState);
            channel.SetMessageHandler<OrbFollowMsg>(OnFollow);
            capi.Event.RegisterRenderer(this, EnumRenderStage.Before, "spectatororb");
            capi.Input.InWorldAction += OnAction;
            this.channel = channel;
            channel.SetMessageHandler<OverlayMsg>(OnOverlay);
            Current = this;
            capi.Event.RegisterRenderer(new OrbLabels(capi, this), EnumRenderStage.Ortho, "spectatororb-labels");

            core = new SimpleParticleProperties(1, 0, 0, new Vec3d(), new Vec3d(), new Vec3f(), new Vec3f(), 0.12f, 0f, 1f, 1f, EnumParticleModel.Quad)
            {
                VertexFlags = 255,
                WithTerrainCollision = false,
                ShouldDieInLiquid = false,
                IgnoreUserConfig = true,
            };
            halo = new SimpleParticleProperties(1, 1, 0, new Vec3d(), new Vec3d(), new Vec3f(-0.25f, -0.25f, -0.25f), new Vec3f(0.5f, 0.5f, 0.5f), 0.5f, 0f, 0.2f, 0.4f, EnumParticleModel.Quad)
            {
                VertexFlags = 200,
                WithTerrainCollision = false,
                OpacityEvolve = EvolvingNatFloat.create(EnumTransformFunction.LINEAR, -255f),
                SizeEvolve = EvolvingNatFloat.create(EnumTransformFunction.LINEAR, -0.2f),
            };
            ApplyLook();
        }

        void OnState(OrbStateMsg msg)
        {
            active = msg.Active;
            if (msg.Color != 0) color = msg.Color;
            if (msg.Size > 0) size = msg.Size;
            if (msg.Speed > 0) speed = msg.Speed;
            if (msg.Boost > 0) boost = msg.Boost;
            ApplyLook();
            if (!active) { followId = 0; Overlay = null; }
        }

        void ApplyLook()
        {
            int r = (color >> 16) & 0xFF, g = (color >> 8) & 0xFF, b = color & 0xFF;
            core.Color = ColorUtil.ToRgba(230, r, g, b);
            halo.Color = ColorUtil.ToRgba(160, r, g, b);
            // Particle size is a guess at scale: tuned so a 0.45 orb reads as roughly half a block.
            core.MinSize = core.MaxSize = size * 2.2f;
        }

        void OnFollow(OrbFollowMsg msg)
        {
            followId = msg.EntityId;
            followName = msg.Name;
            followHeight = msg.Height;
            missingFor = 0;
        }

        /// <summary>As the orb, Shift is a speed boost, so vanilla's Shift-to-descend is blocked (Ctrl descends instead).</summary>
        void OnAction(EnumEntityAction action, bool on, ref EnumHandling handled)
        {
            if (active && on && action == EnumEntityAction.Down) handled = EnumHandling.PreventDefault;
        }

        public void OnRenderFrame(float dt, EnumRenderStage stage)
        {
            var me = capi.World.Player?.Entity;
            if (me == null) return;
            if (active) Fly(me, dt);
            if (followId != 0) DoFollow(me, dt);

            sparkAccum += dt;
            if (sparkAccum < 0.05) return;
            sparkAccum = 0;
            foreach (var plr in capi.World.AllOnlinePlayers)
            {
                var e = plr?.Entity;
                if (e == null || !e.WatchedAttributes.GetBool(OrbServer.VisibleAttr)) continue;
                if (e == me && capi.World.Player.CameraMode == EnumCameraMode.FirstPerson) continue;
                if (e.Pos.Dimension != me.Pos.Dimension) continue;
                if (e.Pos.SquareDistanceTo(me.Pos.XYZ) > 160 * 160) continue;
                var at = e.Pos.XYZ.Add(0, e.LocalEyePos.Y, 0);
                core.MinPos.Set(at);
                halo.MinPos.Set(at.X - 0.15, at.Y - 0.15, at.Z - 0.15);
                halo.AddPos.Set(0.3, 0.3, 0.3);
                capi.World.SpawnParticles(core);
                capi.World.SpawnParticles(halo);
            }
        }

        /// <summary>
        /// Shift held = speed x boost (the client owns its own movement, so setting the multiplier here is enough;
        /// it is re-applied every frame because mode broadcasts from the server reset it). Ctrl = fly down at the
        /// rate Space flies up.
        /// </summary>
        void Fly(EntityPlayer me, float dt)
        {
            var c = me.Controls;
            bool shift = c.ShiftKey || c.Sneak;
            float want = shift ? speed * boost : speed;
            var wd = capi.World.Player.WorldData;
            if (Math.Abs(wd.MoveSpeedMultiplier - want) > 0.001f) wd.MoveSpeedMultiplier = want;
            if (followId == 0 && (c.CtrlKey || c.Sprint) && !c.Jump)
                me.Pos.Y -= Math.Min(dt, 0.1f) * DescendRate * want;
        }

        /// <summary>Blocks per second per unit of speed when flying down with Ctrl (vanilla Space rises at roughly this).</summary>
        const float DescendRate = 6f;

        void DoFollow(EntityPlayer me, float dt)
        {
            if (!active) { followId = 0; return; }
            var c = me.Controls;
            if (c.TriesToMove)
            {
                followId = 0;
                capi.World.Player.ShowChatNotification("Let go of " + followName + ".");
                return;
            }
            var target = capi.World.GetEntityById(followId);
            if (target == null || !target.Alive)
            {
                missingFor += dt;
                if (missingFor > 6)
                {
                    capi.World.Player.ShowChatNotification(target == null ? followName + " is out of sight." : followName + " died.");
                    followId = 0;
                }
                return;
            }
            missingFor = 0;
            // Space / Ctrl raise and lower the view while following.
            if (c.Jump) followHeight = Math.Min(followHeight + dt * 4f, 30f);
            if (c.CtrlKey || c.Sprint) followHeight = Math.Max(followHeight - dt * 4f, -1f);

            var p = target.Pos;
            me.Pos.SetPos(p.X, p.Y + target.LocalEyePos.Y + followHeight - me.LocalEyePos.Y, p.Z);
            me.Pos.Motion.Set(0, 0, 0);
        }

        public void Dispose() { }
    }
}
