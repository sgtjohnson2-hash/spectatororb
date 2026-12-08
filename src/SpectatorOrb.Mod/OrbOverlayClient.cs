using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Cairo;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace SpectatorOrb.Mod
{
    public partial class OrbClient
    {
        /// <summary>The last overlay the server sent; null when not the orb.</summary>
        public OverlayMsg Overlay;
        public long OverlayVersion;

        void OnOverlay(OverlayMsg msg)
        {
            msg.Markers ??= new List<MarkerDto>();
            msg.Labels ??= new List<LabelDto>();
            Overlay = active ? msg : null;
            OverlayVersion++;
        }

        public void SendClick(MarkerDto m) => channel.SendPacket(new OrbClickMsg { EntityId = m.EntityId, X = m.X, Z = m.Z, Name = m.Name });

        public static Vec4f ColorOf(string kind) => kind switch
        {
            "order" => new Vec4f(0.96f, 0.84f, 0.45f, 1f),   // gold
            "clan" => new Vec4f(0.85f, 0.2f, 0.15f, 1f),     // blood red
            "lair" => new Vec4f(0.65f, 0.3f, 0.9f, 1f),      // purple
            "vendetta" => new Vec4f(1f, 0.5f, 0.1f, 1f),     // fire orange
            "herd" => new Vec4f(0.4f, 0.8f, 0.3f, 1f),       // green
            "shoal" => new Vec4f(0.3f, 0.6f, 1f, 1f),        // blue
            _ => new Vec4f(1f, 1f, 1f, 1f),
        };
    }

    /// <summary>Name and job over each NPC the server labelled, drawn like vanilla name tags.</summary>
    public class OrbLabels : IRenderer
    {
        readonly ICoreClientAPI capi;
        readonly OrbClient client;
        readonly Dictionary<long, (string Text, LoadedTexture Tex)> cache = new();
        readonly CairoFont font;
        long seenVersion = -1;

        public double RenderOrder => 0.9;
        public int RenderRange => 999;

        public OrbLabels(ICoreClientAPI capi, OrbClient client)
        {
            this.capi = capi;
            this.client = client;
            font = new CairoFont(20, GuiStyle.StandardFontName, ColorUtil.WhiteArgbDouble);
        }

        public void OnRenderFrame(float dt, EnumRenderStage stage)
        {
            var ov = client.Overlay;
            if (ov == null || !ov.ShowLabels || ov.Labels.Count == 0)
            {
                if (cache.Count > 0) Clear();
                return;
            }
            if (seenVersion != client.OverlayVersion) Refresh(ov);

            var render = capi.Render;
            var me = capi.World.Player.Entity;
            foreach (var lbl in ov.Labels)
            {
                if (!cache.TryGetValue(lbl.EntityId, out var c)) continue;
                var e = capi.World.GetEntityById(lbl.EntityId);
                if (e == null || !e.Alive) continue;
                var above = new Vec3d(e.Pos.X, e.Pos.InternalY + e.SelectionBox.Y2 + 0.5, e.Pos.Z);
                var p = MatrixToolsd.Project(above, render.PerspectiveProjectionMat, render.PerspectiveViewMat, render.FrameWidth, render.FrameHeight);
                if (p.Z < 0) continue;
                float scale = Math.Min(1f, 4f / Math.Max(1f, (float)p.Z));
                if (scale > 0.75f) scale = 0.75f + (scale - 0.75f) / 2f;
                scale = Math.Max(scale, 0.35f);
                float w = c.Tex.Width * scale, h = c.Tex.Height * scale;
                render.Render2DTexture(c.Tex.TextureId, (float)p.X - w / 2, render.FrameHeight - (float)p.Y - h, w, h, 20f, null);
            }
        }

        void Refresh(OverlayMsg ov)
        {
            seenVersion = client.OverlayVersion;
            var keep = new HashSet<long>();
            foreach (var lbl in ov.Labels)
            {
                keep.Add(lbl.EntityId);
                if (cache.TryGetValue(lbl.EntityId, out var c) && c.Text == lbl.Text) continue;
                c.Tex?.Dispose();
                var tex = capi.Gui.TextTexture.GenUnscaledTextTexture(lbl.Text ?? "", font, new TextBackground
                {
                    FillColor = GuiStyle.DialogDefaultBgColor,
                    Padding = 3,
                    Radius = GuiStyle.ElementBGRadius,
                });
                cache[lbl.EntityId] = (lbl.Text, tex);
            }
            foreach (var id in cache.Keys.Where(k => !keep.Contains(k)).ToList())
            {
                cache[id].Tex?.Dispose();
                cache.Remove(id);
            }
        }

        void Clear()
        {
            foreach (var c in cache.Values) c.Tex?.Dispose();
            cache.Clear();
            seenVersion = -1;
        }

        public void Dispose() => Clear();
    }

    /// <summary>
    /// "Spectator Orb" layer on the world map (M): the Order's lands as gold rings, ork clans, dragon lairs and
    /// vendettas, Living Wild herds and shoals near you. Hover for the name, left-click to follow it (if it is a
    /// creature the server knows) or jump over it. Shows nothing unless you are the orb.
    /// </summary>
    public class OrbMapLayer : MapLayer
    {
        readonly ICoreClientAPI capi;
        LoadedTexture dot, ring;
        readonly Dictionary<string, LoadedTexture> names = new();
        Vec2f view = new Vec2f();
        MarkerDto hover;

        public override string Title => "Spectator Orb";
        public override string LayerGroupCode => "spectatororb";
        public override EnumMapAppSide DataSide => EnumMapAppSide.Client;
        public override bool RequireChunkLoaded => false;

        public OrbMapLayer(ICoreAPI api, IWorldMapManager mapSink) : base(api, mapSink)
        {
            capi = api as ICoreClientAPI;
            ZIndex = 3;
        }

        public override void OnLoaded()
        {
            if (capi == null) return;
            dot = Circle(32, filled: true);
            ring = Circle(256, filled: false);
        }

        LoadedTexture Circle(int size, bool filled)
        {
            using var surface = new ImageSurface(Format.Argb32, size, size);
            using var ctx = new Context(surface);
            ctx.SetSourceRGBA(1, 1, 1, 1);
            if (filled)
            {
                ctx.Arc(size / 2.0, size / 2.0, size / 2.0 - 3, 0, 2 * Math.PI);
                ctx.Fill();
                ctx.SetSourceRGBA(0, 0, 0, 0.8);
                ctx.LineWidth = 2.5;
                ctx.Arc(size / 2.0, size / 2.0, size / 2.0 - 3, 0, 2 * Math.PI);
                ctx.Stroke();
            }
            else
            {
                ctx.LineWidth = 3;
                ctx.Arc(size / 2.0, size / 2.0, size / 2.0 - 2, 0, 2 * Math.PI);
                ctx.Stroke();
            }
            var tex = new LoadedTexture(capi);
            capi.Gui.LoadOrUpdateCairoTexture(surface, true, ref tex);
            return tex;
        }

        IEnumerable<MarkerDto> Markers()
        {
            var ov = OrbClient.Current?.Overlay;
            if (ov == null || !ov.ShowMarkers || OrbClient.Current?.Active != true) return Enumerable.Empty<MarkerDto>();
            return ov.Markers;
        }

        public override void Render(GuiElementMap map, float dt)
        {
            if (capi == null || dot == null) return;
            float ui = RuntimeEnv.GUIScale;
            var vb = map.CurrentBlockViewBounds;
            float pxPerBlock = vb.X2 > vb.X1 ? (float)(map.Bounds.InnerWidth / (vb.X2 - vb.X1)) : map.ZoomLevel;
            foreach (var m in Markers())
            {
                map.TranslateWorldPosToViewPos(new Vec3d(m.X, m.Y, m.Z), ref view);
                float rad = m.Radius > 0 ? m.Radius * pxPerBlock : 0;
                float slack = Math.Max(20, rad);
                if (view.X < -slack || view.Y < -slack || view.X > map.Bounds.OuterWidth + slack || view.Y > map.Bounds.OuterHeight + slack) continue;
                float x = (float)(map.Bounds.renderX + view.X), y = (float)(map.Bounds.renderY + view.Y);
                var col = OrbClient.ColorOf(m.Kind);
                if (rad > 4)
                    capi.Render.Render2DTexture(ring.TextureId, x - rad, y - rad, rad * 2, rad * 2, 50, new Vec4f(col.R, col.G, col.B, 0.8f));
                float s = (m == hover ? 16 : 11) * ui;
                capi.Render.Render2DTexture(dot.TextureId, x - s / 2, y - s / 2, s, s, 51, col);
                if (pxPerBlock >= 0.25f || m == hover)
                {
                    var tex = NameTex(m.Name);
                    capi.Render.Render2DTexture(tex.TextureId, x - tex.Width / 2f, y + s / 2 + 2, tex.Width, tex.Height, 52, null);
                }
            }
        }

        LoadedTexture NameTex(string name)
        {
            name ??= "";
            if (names.TryGetValue(name, out var t)) return t;
            if (names.Count > 400) { foreach (var v in names.Values) v.Dispose(); names.Clear(); }
            t = capi.Gui.TextTexture.GenUnscaledTextTexture(name, CairoFont.WhiteSmallText(), new TextBackground { FillColor = new double[] { 0, 0, 0, 0.55 }, Padding = 2, Radius = 2 });
            names[name] = t;
            return t;
        }

        MarkerDto Hit(MouseEvent args, GuiElementMap map)
        {
            float reach = 9 * RuntimeEnv.GUIScale;
            MarkerDto best = null;
            double bestD = double.MaxValue;
            foreach (var m in Markers())
            {
                map.TranslateWorldPosToViewPos(new Vec3d(m.X, m.Y, m.Z), ref view);
                double dx = args.X - (map.Bounds.renderX + view.X), dy = args.Y - (map.Bounds.renderY + view.Y);
                double d = dx * dx + dy * dy;
                if (d < reach * reach && d < bestD) { best = m; bestD = d; }
            }
            return best;
        }

        public override void OnMouseMoveClient(MouseEvent args, GuiElementMap mapElem, StringBuilder hoverText)
        {
            hover = Hit(args, mapElem);
            if (hover != null)
                hoverText.AppendLine(hover.Name + (hover.EntityId != 0 ? "\nClick to follow" : "\nClick to fly there"));
        }

        public override void OnMouseUpClient(MouseEvent args, GuiElementMap mapElem)
        {
            if (args.Button != EnumMouseButton.Left) return;
            var m = Hit(args, mapElem);
            if (m == null) return;
            OrbClient.Current?.SendClick(m);
            args.Handled = true;
        }

        public override void Dispose()
        {
            dot?.Dispose(); ring?.Dispose();
            foreach (var t in names.Values) t.Dispose();
            names.Clear();
        }
    }
}
