using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ClaudeAccountSync
{
    internal sealed class NetworkGuardAnimator
    {
        bool initialized;
        bool lastLocked;
        bool lastWarning;
        bool lastEnabled;

        public float LockProgress { get; private set; }
        public float ImpactRipple { get; private set; }
        public float UnlockRipple { get; private set; }
        public float PulseTime { get; private set; }
        public int FrameCount { get; private set; }
        public bool TargetLocked { get; private set; }
        public bool TargetWarning { get; private set; }
        public bool TargetEnabled { get; private set; }

        public bool IsTransitioning
        {
            get
            {
                float target = TargetLocked ? 1f : 0f;
                return Math.Abs(LockProgress - target) > 0.001f || ImpactRipple > 0f || UnlockRipple > 0f;
            }
        }

        public void SyncState(bool locked, bool warning, bool enabled)
        {
            TargetLocked = locked;
            TargetWarning = warning;
            TargetEnabled = enabled;

            if (!initialized)
            {
                initialized = true;
                lastLocked = locked;
                lastWarning = warning;
                lastEnabled = enabled;
                LockProgress = locked ? 1f : 0f;
                ImpactRipple = 0f;
                UnlockRipple = 0f;
                return;
            }

            if (!lastLocked && locked)
            {
                ImpactRipple = 0.001f;
                UnlockRipple = 0f;
            }
            else if (lastLocked && !locked)
            {
                UnlockRipple = 0.001f;
                ImpactRipple = 0f;
            }

            lastLocked = locked;
            lastWarning = warning;
            lastEnabled = enabled;
        }

        public void TriggerLockEntrance()
        {
            initialized = true;
            TargetLocked = true;
            lastLocked = true;
            LockProgress = 0.14f;
            ImpactRipple = 0.001f;
            UnlockRipple = 0f;
        }

        public bool Step(float dtSeconds)
        {
            if (dtSeconds <= 0f) return false;
            PulseTime += dtSeconds;
            FrameCount++;

            bool dirty = false;
            float target = TargetLocked ? 1f : 0f;
            if (Math.Abs(LockProgress - target) > 0.0005f)
            {
                float delta = 2.25f * dtSeconds;
                if (LockProgress < target)
                    LockProgress = Math.Min(target, LockProgress + delta);
                else
                    LockProgress = Math.Max(target, LockProgress - delta);
                dirty = true;
            }
            else
            {
                LockProgress = target;
            }

            if (ImpactRipple > 0f)
            {
                ImpactRipple += 1.18f * dtSeconds;
                if (ImpactRipple >= 1f) ImpactRipple = 0f;
                dirty = true;
            }

            if (UnlockRipple > 0f)
            {
                UnlockRipple += 1.32f * dtSeconds;
                if (UnlockRipple >= 1f) UnlockRipple = 0f;
                dirty = true;
            }

            // Ambient breathing for active护航 / 预警 / 锁死 / 扫光.
            if (TargetLocked || TargetEnabled) dirty = true;
            return dirty;
        }

        public void SetPreviewPose(float lockProgress, float impactRipple, float unlockRipple, float pulseTime)
        {
            initialized = true;
            LockProgress = GuardVisuals.Clamp01(lockProgress);
            ImpactRipple = GuardVisuals.Clamp01(impactRipple);
            UnlockRipple = GuardVisuals.Clamp01(unlockRipple);
            PulseTime = Math.Max(0f, pulseTime);
        }
    }

    internal static class GuardVisuals
    {
        public static Color DangerInk
        {
            get { return Theme.Dark ? Color.FromArgb(255, 240, 128, 104) : Color.FromArgb(255, 184, 52, 34); }
        }

        public static Color DangerSoft
        {
            get { return Theme.Mix(Theme.Surface, DangerInk, Theme.Dark ? 0.22f : 0.10f); }
        }

        public static Color WarnInk { get { return Theme.Accent; } }

        public static Color WarnSoft
        {
            get { return Theme.Mix(Theme.Surface, Theme.AccentSoft, Theme.Dark ? 0.65f : 0.55f); }
        }

        public static Color OkInk { get { return Theme.Green; } }

        public static Color OkSoft
        {
            get { return Theme.Mix(Theme.Surface, Theme.Green, Theme.Dark ? 0.18f : 0.10f); }
        }

        public static float Clamp01(float v) { return v < 0f ? 0f : (v > 1f ? 1f : v); }

        public static float SmoothStep(float t)
        {
            t = Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        public static float EaseOutCubic(float t)
        {
            t = Clamp01(t);
            float inv = 1f - t;
            return 1f - inv * inv * inv;
        }

        public static float EaseOutBack(float t)
        {
            t = Clamp01(t);
            const float c1 = 1.15f;
            const float c3 = c1 + 1f;
            float u = t - 1f;
            return 1f + c3 * u * u * u + c1 * u * u;
        }

        public static Color StateAccentColor(float lockProgress, bool warning, bool enabled)
        {
            Color baseColor = !enabled ? Theme.Muted : (warning ? WarnInk : OkInk);
            return Theme.Mix(baseColor, DangerInk, Clamp01(lockProgress));
        }

        public static Color HeroFillColor(float lockProgress, bool warning, bool enabled)
        {
            Color baseFill = !enabled ? Theme.Surface : (warning ? WarnSoft : Theme.Mix(Theme.Surface, OkInk, Theme.Dark ? 0.11f : 0.055f));
            return Theme.Mix(baseFill, DangerSoft, Clamp01(lockProgress));
        }

        public static void DrawCardShell(Graphics g, RectangleF bounds, Color fill, Color border, float borderWidth, float radius)
        {
            if (bounds.Width < 4f || bounds.Height < 4f) return;
            var shadeRect = new RectangleF(bounds.X, bounds.Y + 1.2f, bounds.Width, bounds.Height);
            using (GraphicsPath shade = Theme.Round(shadeRect, radius))
            using (var sb = new SolidBrush(Color.FromArgb(Theme.Dark ? 42 : 12, 0, 0, 0)))
                g.FillPath(sb, shade);

            using (GraphicsPath shape = Theme.Round(bounds, radius))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, shape);
                using (var p = new Pen(border, borderWidth)) g.DrawPath(p, shape);
            }
        }

        public static void DrawShimmerStrip(Graphics g, RectangleF cardRect, float radius, Color barColor, float pulseTime, bool shimmering)
        {
            if (cardRect.Width < 12f || cardRect.Height < 12f) return;
            float stripH = Math.Max(3f, Theme.S(radius > 0.5f ? 3 : 4));
            GraphicsState state = g.Save();
            GraphicsPath clipPath = radius > 0.5f ? Theme.Round(cardRect, radius) : null;
            try
            {
                if (clipPath != null) g.SetClip(clipPath);
                else g.SetClip(cardRect);

                var strip = new RectangleF(cardRect.X, cardRect.Y, cardRect.Width, stripH);
                using (var baseBrush = new SolidBrush(Color.FromArgb(shimmering ? 225 : 150, barColor)))
                    g.FillRectangle(baseBrush, strip);

                if (shimmering)
                {
                    float phase = (pulseTime * 0.52f) % 1.45f - 0.22f;
                    float sweepW = Math.Max(Theme.S(70), cardRect.Width * 0.28f);
                    float sx = cardRect.X + phase * cardRect.Width - sweepW * 0.5f;
                    var sweepRect = new RectangleF(sx, cardRect.Y, sweepW, stripH);
                    if (sweepRect.Right > cardRect.X && sweepRect.X < cardRect.Right)
                    {
                        using (var grad = new LinearGradientBrush(
                            new PointF(sweepRect.X, strip.Y),
                            new PointF(sweepRect.Right, strip.Y),
                            Color.FromArgb(0, 255, 245, 240),
                            Color.FromArgb(0, 255, 245, 240)))
                        {
                            var cb = new ColorBlend(3);
                            cb.Positions = new[] { 0f, 0.5f, 1f };
                            cb.Colors = new[]
                            {
                                Color.FromArgb(0, 255, 245, 240),
                                Color.FromArgb(Theme.Dark ? 165 : 185, 255, 248, 244),
                                Color.FromArgb(0, 255, 245, 240)
                            };
                            grad.InterpolationColors = cb;
                            g.FillRectangle(grad, sweepRect);
                        }
                    }
                }
            }
            finally
            {
                if (clipPath != null) clipPath.Dispose();
                g.Restore(state);
            }
        }

        public static int MeasureChipWidth(Graphics g, string text, Font font, bool withDot)
        {
            int textW = TextRenderer.MeasureText(g, text ?? string.Empty, font, Size.Empty,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
            int padX = Theme.S(9);
            int dotGap = withDot ? Theme.S(11) : 0;
            return padX * 2 + dotGap + textW;
        }

        public static int DrawStatusChip(Graphics g, int x, int y, int height, string text, Font font, Color ink, Color fill, bool withDot, float dotHaloAlpha)
        {
            int w = MeasureChipWidth(g, text, font, withDot);
            var rect = new RectangleF(x + 0.5f, y + 0.5f, w - 1f, height - 1f);
            using (GraphicsPath pill = Theme.Round(rect, (height - 1f) / 2f))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, pill);
                using (var p = new Pen(Theme.Mix(Theme.Line, ink, 0.25f))) g.DrawPath(p, pill);
            }
            int textLeft = x + Theme.S(9);
            if (withDot)
            {
                float dotD = Math.Max(4f, Theme.S(5));
                float dcx = x + Theme.S(11);
                float dcy = y + height / 2f;
                if (dotHaloAlpha > 0.02f)
                {
                    float haloD = dotD + Theme.S(5) * dotHaloAlpha;
                    using (var hb = new SolidBrush(Color.FromArgb((int)(52 * dotHaloAlpha), ink)))
                        g.FillEllipse(hb, dcx - haloD / 2f, dcy - haloD / 2f, haloD, haloD);
                }
                using (var db = new SolidBrush(ink))
                    g.FillEllipse(db, dcx - dotD / 2f, dcy - dotD / 2f, dotD, dotD);
                textLeft += Theme.S(11);
            }
            TextRenderer.DrawText(g, text ?? string.Empty, font,
                new Rectangle(textLeft, y, Math.Max(0, x + w - Theme.S(8) - textLeft), height), ink,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            return w;
        }

        public static GraphicsPath CreateShieldPath(float cx, float cy, float w, float h)
        {
            float left = cx - w * 0.5f;
            float right = cx + w * 0.5f;
            float top = cy - h * 0.5f;
            float bottom = cy + h * 0.5f;
            float shoulderY = top + h * 0.16f;
            float waistY = top + h * 0.56f;

            var path = new GraphicsPath();
            path.AddBezier(cx, top, cx + w * 0.22f, top + h * 0.02f, right - w * 0.08f, top + h * 0.10f, right, shoulderY);
            path.AddBezier(right, shoulderY, right, waistY - h * 0.05f, right - w * 0.09f, waistY + h * 0.22f, cx, bottom);
            path.AddBezier(cx, bottom, left + w * 0.09f, waistY + h * 0.22f, left, waistY - h * 0.05f, left, shoulderY);
            path.AddBezier(left, shoulderY, left + w * 0.08f, top + h * 0.10f, cx - w * 0.22f, top + h * 0.02f, cx, top);
            path.CloseFigure();
            return path;
        }

        public static void DrawAnimatedShield(Graphics g, RectangleF slot, NetworkGuardAnimator anim, bool locked, bool warning, bool enabled)
        {
            float lp = anim != null ? anim.LockProgress : (locked ? 1f : 0f);
            float pulse = anim != null ? anim.PulseTime : 0f;
            float impact = anim != null ? anim.ImpactRipple : 0f;
            float unlock = anim != null ? anim.UnlockRipple : 0f;

            Color accent = StateAccentColor(lp, warning, enabled);
            float cx = slot.X + slot.Width * 0.5f;
            float cy = slot.Y + slot.Height * 0.5f;

            // Soft emblem backing circle/tile.
            Color slotFill = Theme.Mix(Theme.Surface, accent, Theme.Dark ? 0.16f : 0.10f);
            using (GraphicsPath tile = Theme.Round(slot, Theme.S(14)))
            {
                using (var tb = new SolidBrush(slotFill)) g.FillPath(tb, tile);
                using (var tp = new Pen(Theme.Mix(Theme.Line, accent, 0.26f))) g.DrawPath(tp, tile);
            }

            // Ambient breathing halo.
            if (enabled || lp > 0.05f)
            {
                float speed = lp > 0.5f ? 3.1f : (warning ? 3.8f : 2.3f);
                float breath = 0.5f + 0.5f * (float)Math.Sin(pulse * speed);
                float haloR = slot.Width * (0.36f + 0.06f * breath);
                int haloAlpha = lp > 0.5f ? (18 + (int)(20 * breath)) : (14 + (int)(16 * breath));
                using (var hb = new SolidBrush(Color.FromArgb(haloAlpha, accent)))
                    g.FillEllipse(hb, cx - haloR, cy - haloR, haloR * 2f, haloR * 2f);

                if (warning && lp < 0.5f)
                {
                    float scanT = (pulse * 0.85f) % 1f;
                    float scanR = slot.Width * (0.30f + 0.24f * scanT);
                    int scanAlpha = (int)(120 * (1f - scanT));
                    if (scanAlpha > 2)
                        using (var sp = new Pen(Color.FromArgb(scanAlpha, WarnInk), Math.Max(1.2f, Theme.Dpi / 80f)))
                            g.DrawEllipse(sp, cx - scanR, cy - scanR, scanR * 2f, scanR * 2f);
                }
            }

            // Lockdown impact ripples (two concentric expanding waves).
            if (impact > 0f && impact < 1f)
            {
                for (int r = 0; r < 2; r++)
                {
                    float localT = Clamp01((impact - r * 0.18f) / 0.82f);
                    if (localT <= 0f || localT >= 1f) continue;
                    float ease = EaseOutCubic(localT);
                    float radius = slot.Width * (0.28f + 0.38f * ease);
                    int alpha = (int)((r == 0 ? 185 : 130) * (1f - ease));
                    float stroke = Math.Max(1f, Theme.S(2) * (1f - ease * 0.6f));
                    if (alpha > 2)
                        using (var rp = new Pen(Color.FromArgb(alpha, DangerInk), stroke))
                            g.DrawEllipse(rp, cx - radius, cy - radius, radius * 2f, radius * 2f);
                }
            }

            // Unlock recovery ripple.
            if (unlock > 0f && unlock < 1f)
            {
                float ease = EaseOutCubic(unlock);
                float radius = slot.Width * (0.30f + 0.34f * ease);
                int alpha = (int)(155 * (1f - ease));
                if (alpha > 2)
                    using (var up = new Pen(Color.FromArgb(alpha, OkInk), Math.Max(1.2f, Theme.S(2) * (1f - ease * 0.5f))))
                        g.DrawEllipse(up, cx - radius, cy - radius, radius * 2f, radius * 2f);
            }

            float sw = slot.Width * 0.52f;
            float sh = slot.Height * 0.58f;
            using (GraphicsPath shield = CreateShieldPath(cx, cy, sw, sh))
            {
                var sBounds = new RectangleF(cx - sw * 0.5f, cy - sh * 0.5f, sw, sh);
                using (var fill = new LinearGradientBrush(
                    new PointF(cx, sBounds.Top),
                    new PointF(cx, sBounds.Bottom),
                    Color.FromArgb(Theme.Dark ? 68 : 44, accent),
                    Color.FromArgb(Theme.Dark ? 24 : 14, accent)))
                {
                    g.FillPath(fill, shield);
                }

                // Mechanical blast-gate shutters closing inside the shield as lockProgress rises.
                if (lp > 0.01f)
                {
                    float gateT = EaseOutCubic(Clamp01(lp / 0.62f));
                    GraphicsState clipSave = g.Save();
                    g.SetClip(shield);
                    float halfW = (sw * 0.52f) * gateT;
                    int gateAlpha = (int)((Theme.Dark ? 72 : 48) * gateT);
                    using (var gateBrush = new SolidBrush(Color.FromArgb(gateAlpha, DangerInk)))
                    {
                        g.FillRectangle(gateBrush, cx - sw * 0.52f, sBounds.Top, halfW, sh);
                        g.FillRectangle(gateBrush, cx + sw * 0.52f - halfW, sBounds.Top, halfW, sh);
                    }
                    if (gateT < 0.98f)
                    {
                        int seamAlpha = (int)(120 * (1f - gateT * 0.5f));
                        using (var seamPen = new Pen(Color.FromArgb(seamAlpha, DangerInk), 1.2f))
                        {
                            g.DrawLine(seamPen, cx - sw * 0.52f + halfW, sBounds.Top, cx - sw * 0.52f + halfW, sBounds.Bottom);
                            g.DrawLine(seamPen, cx + sw * 0.52f - halfW, sBounds.Top, cx + sw * 0.52f - halfW, sBounds.Bottom);
                        }
                    }
                    g.Restore(clipSave);
                }

                float shieldStroke = Math.Max(1.6f, Theme.Dpi / 54f);
                using (var sp = new Pen(accent, shieldStroke))
                {
                    sp.LineJoin = LineJoin.Round;
                    g.DrawPath(sp, shield);
                }
            }

            // Inner symbol: transition smoothly between checkmark/warning/paused and mechanical padlock.
            float unlockedAlpha = Clamp01(1f - lp / 0.45f);
            if (unlockedAlpha > 0.03f)
            {
                Color symColor = Color.FromArgb((int)(255 * unlockedAlpha), accent);
                float strokeW = Math.Max(1.8f, Theme.Dpi / 48f);
                using (var p = new Pen(symColor, strokeW))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    p.LineJoin = LineJoin.Round;
                    if (!enabled)
                    {
                        float barH = sh * 0.24f;
                        float dx = sw * 0.13f;
                        g.DrawLine(p, cx - dx, cy - barH * 0.5f, cx - dx, cy + barH * 0.5f);
                        g.DrawLine(p, cx + dx, cy - barH * 0.5f, cx + dx, cy + barH * 0.5f);
                    }
                    else if (warning)
                    {
                        g.DrawLine(p, cx, cy - sh * 0.16f, cx, cy + sh * 0.03f);
                        using (var db = new SolidBrush(symColor))
                        {
                            float r = Math.Max(1.6f, strokeW * 0.85f);
                            g.FillEllipse(db, cx - r, cy + sh * 0.12f - r, r * 2f, r * 2f);
                        }
                    }
                    else
                    {
                        g.DrawLines(p, new[]
                        {
                            new PointF(cx - sw * 0.18f, cy + sh * 0.01f),
                            new PointF(cx - sw * 0.03f, cy + sh * 0.14f),
                            new PointF(cx + sw * 0.20f, cy - sh * 0.13f)
                        });
                    }
                }
            }

            float lockAlphaT = Clamp01((lp - 0.14f) / 0.86f);
            if (lockAlphaT > 0.02f)
            {
                float latch = EaseOutBack(lockAlphaT);
                int a = (int)(255 * Clamp01(lockAlphaT * 1.4f));
                Color lockInk = Color.FromArgb(a, accent);

                float bodyW = sw * 0.42f;
                float bodyH = sh * 0.28f;
                float bodyX = cx - bodyW * 0.5f;
                float bodyY = cy - bodyH * 0.15f;

                // Shackle drops smoothly into locked seating.
                float shackleW = bodyW * 0.62f;
                float shackleH = bodyH * 0.92f;
                float dropOffset = (1f - latch) * (sh * 0.14f);
                float shackleX = cx - shackleW * 0.5f;
                float shackleY = bodyY - shackleH * 0.62f - dropOffset;

                using (var shacklePen = new Pen(lockInk, Math.Max(1.6f, Theme.Dpi / 56f)))
                {
                    shacklePen.StartCap = LineCap.Round;
                    shacklePen.EndCap = LineCap.Round;
                    g.DrawArc(shacklePen, shackleX, shackleY, shackleW, shackleH, 180f, 180f);
                    float legBottom = bodyY + 1f;
                    g.DrawLine(shacklePen, shackleX, shackleY + shackleH * 0.5f, shackleX, legBottom);
                    g.DrawLine(shacklePen, shackleX + shackleW, shackleY + shackleH * 0.5f, shackleX + shackleW, Math.Max(shackleY + shackleH * 0.5f, legBottom - (1f - latch) * sh * 0.09f));
                }

                using (GraphicsPath lockBody = Theme.Round(new RectangleF(bodyX, bodyY, bodyW, bodyH), Math.Max(2f, Theme.S(3))))
                {
                    using (var lb = new SolidBrush(lockInk)) g.FillPath(lb, lockBody);
                    // Keyhole highlight.
                    Color keyFill = Color.FromArgb(a, Theme.Surface);
                    float kr = Math.Max(1.5f, bodyW * 0.12f);
                    float ky = bodyY + bodyH * 0.42f;
                    using (var kb = new SolidBrush(keyFill))
                        g.FillEllipse(kb, cx - kr, ky - kr, kr * 2f, kr * 2f);
                    using (var kp = new Pen(keyFill, Math.Max(1.2f, kr * 0.9f)))
                    {
                        kp.StartCap = LineCap.Round;
                        kp.EndCap = LineCap.Round;
                        g.DrawLine(kp, cx, ky, cx, bodyY + bodyH * 0.78f);
                    }
                }
            }
        }

        public static void DrawLayerGlyph(Graphics g, RectangleF box, int layerIndex, Color ink)
        {
            var state = g.Save();
            g.TranslateTransform(box.X, box.Y);
            g.ScaleTransform(box.Width / 20f, box.Height / 20f);
            using (var pen = new Pen(ink, 1.5f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                if (layerIndex == 0)
                {
                    // Kernel WFP Lock: shield-chip silhouette.
                    g.DrawRectangle(pen, 4f, 4f, 12f, 12f);
                    g.DrawLine(pen, 7f, 2f, 7f, 4f);
                    g.DrawLine(pen, 13f, 2f, 13f, 4f);
                    g.DrawLine(pen, 7f, 16f, 7f, 18f);
                    g.DrawLine(pen, 13f, 16f, 13f, 18f);
                    g.DrawLine(pen, 2f, 7f, 4f, 7f);
                    g.DrawLine(pen, 2f, 13f, 4f, 13f);
                    g.DrawLine(pen, 16f, 7f, 18f, 7f);
                    g.DrawLine(pen, 16f, 13f, 18f, 13f);
                    g.DrawRectangle(pen, 7.5f, 8.5f, 5f, 4.5f);
                    g.DrawArc(pen, 8.3f, 6f, 3.4f, 3.5f, 180f, 180f);
                }
                else if (layerIndex == 1)
                {
                    // Zero DNS Leak: guarded network globe / node route.
                    g.DrawEllipse(pen, 3f, 3f, 14f, 14f);
                    g.DrawEllipse(pen, 6.8f, 3f, 6.4f, 14f);
                    g.DrawLine(pen, 3.3f, 10f, 16.7f, 10f);
                }
                else
                {
                    // Hosts Blackhole: concentric containment ring with diagonal guard bar.
                    g.DrawEllipse(pen, 3f, 3f, 14f, 14f);
                    g.DrawEllipse(pen, 7f, 7f, 6f, 6f);
                    g.DrawLine(pen, 5f, 15f, 15f, 5f);
                }
            }
            g.Restore(state);
        }

        public static void DrawActionGlyph(Graphics g, RectangleF box, int kind, Color ink)
        {
            var state = g.Save();
            g.TranslateTransform(box.X, box.Y);
            g.ScaleTransform(box.Width / 16f, box.Height / 16f);
            using (var pen = new Pen(ink, 1.4f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                if (kind == 0)
                {
                    // Gate reject / disconnect.
                    g.DrawEllipse(pen, 2f, 2f, 12f, 12f);
                    g.DrawLine(pen, 4.5f, 11.5f, 11.5f, 4.5f);
                }
                else if (kind == 1)
                {
                    // Four-endpoint lock.
                    g.DrawRectangle(pen, 3.5f, 7f, 9f, 6.5f);
                    g.DrawArc(pen, 5.2f, 2.5f, 5.6f, 6f, 180f, 180f);
                }
                else
                {
                    // Manual verify recovery.
                    g.DrawArc(pen, 2.5f, 2.5f, 11f, 11f, 30f, 280f);
                    g.DrawLines(pen, new[] { new PointF(6f, 8.2f), new PointF(7.6f, 10f), new PointF(11f, 6f) });
                }
            }
            g.Restore(state);
        }

        public static string FormatLocalTime(string isoUtc)
        {
            if (string.IsNullOrWhiteSpace(isoUtc)) return string.Empty;
            DateTimeOffset dto;
            return DateTimeOffset.TryParse(isoUtc, out dto) ? dto.ToLocalTime().ToString("HH:mm:ss") : string.Empty;
        }
    }

    internal sealed class GuardScrollHost : System.Windows.Forms.Panel
    {
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr h, string app, string idList);

        protected override Point ScrollToControl(Control activeControl)
        {
            // Keep current scroll offset; never snap viewport back to top buttons during background refresh.
            return DisplayRectangle.Location;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (Theme.Dark)
            {
                try { SetWindowTheme(Handle, "DarkMode_Explorer", null); } catch { }
            }
        }
    }

    internal sealed class NetworkGuardCanvas : Control
    {
        internal const int CollapsedVisibleEvents = 3;
        internal const int DefaultVisibleEvents = 12;

        internal sealed class DefenseLayerInfo
        {
            public string Title;
            public string Badge;
            public string Detail;
            public string Tooltip;
            public Color Ink;
            public Color BadgeFill;
            public bool HighlightAlert;
        }

        internal sealed class TelemetryRowInfo
        {
            public string Key;
            public string Value;
            public string Tag;
            public string Tooltip;
            public Color ValueInk;
            public Color DotInk;
        }

        internal sealed class TimelineEventInfo
        {
            public string Time;
            public string Tag;
            public string Message;
            public Color Ink;
            public Color TagFill;
            public bool IsLock;
            public Rectangle RowBounds;
            public Rectangle TextBounds;
        }

        public readonly Pill UnlockBtn = new Pill("核验并解锁", PillKind.Primary);
        public readonly Pill RestoreUnlockBtn = new Pill("切回节点并解锁", PillKind.Ghost);
        public readonly Pill ManualLockBtn = new Pill("一键暂停锁死", PillKind.Ghost);
        public readonly Pill CheckNowBtn = new Pill("立即检测", PillKind.Ghost);
        public readonly Pill CalibrateBtn = new Pill("标定当前节点", PillKind.Quiet);
        public readonly Pill ConfigureBtn = new Pill("配置节点与规则", PillKind.Ghost);
        public readonly Pill SetupBtn = new Pill("配置我的节点", PillKind.Primary);
        public readonly Pill FixStartupBtn = new Pill("一键禁用自启", PillKind.Primary);
        public readonly Toggle AutoGuardToggle = new Toggle("实时自动熔断");
        public readonly Toggle AutoUnlockToggle = new Toggle("自动解锁");
        public readonly Pill ToggleEventsBtn = new Pill("展开全部记录", PillKind.Quiet);

        readonly ToolTip tip = new ToolTip { InitialDelay = 300, ReshowDelay = 120, AutoPopDelay = 15000 };

        Font heroTitleFont;
        Font cardTitleFont;
        Font bodyFont;
        Font smallFont;
        Font chipFont;
        Font layerTitleFont;

        NetworkGuardConfig config = new NetworkGuardConfig();
        NetworkGuardState state = new NetworkGuardState();
        NetworkGuardAnimator animator = new NetworkGuardAnimator();
        bool busy;
        bool showAllEvents;

        string heroChipText = "检测中";
        string latencyChipText;
        string heroTitleText = "护盾初始化中";
        string heroDetailText = "正在探测代理与规则状态…";
        string auditTimeText = string.Empty;
        string eventsSummaryText = "0 条记录";

        readonly DefenseLayerInfo[] layers = new DefenseLayerInfo[3];
        readonly TelemetryRowInfo[] telemetryRows = new TelemetryRowInfo[9];
        readonly List<TimelineEventInfo> timelineEvents = new List<TimelineEventInfo>();

        Rectangle heroRect;
        Rectangle heroShieldSlot;
        Rectangle heroTextBounds;
        Rectangle heroTitleBounds;
        Rectangle heroDetailBounds;
        Rectangle checkpointLaneRect;
        Rectangle setupRect;
        Rectangle setupTextBounds;
        Rectangle startupAlertRect;
        Rectangle startupAlertTextBounds;
        Rectangle layersRect;
        readonly Rectangle[] layerRects = new Rectangle[3];
        Rectangle metricsRect;
        readonly Rectangle[] metricRowRects = new Rectangle[9];
        Rectangle timelineRect;

        int hoverLayer = -1;
        int hoverMetric = -1;
        string lastTooltip;

        public int DesiredHeight { get; private set; }
        public Rectangle HeroCardRect { get { return heroRect; } }
        internal Rectangle CheckpointLaneRect { get { return checkpointLaneRect; } }
        internal int VisibleTimelineCount { get { return timelineEvents.Count; } }
        public bool ShowAllEvents
        {
            get { return showAllEvents; }
            set
            {
                if (showAllEvents == value) return;
                showAllEvents = value;
                RebuildTimelineItems();
                RecalculateLayout(true);
                Invalidate();
            }
        }

        public event EventHandler LayoutHeightChanged;

        public NetworkGuardCanvas()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
            ForeColor = Theme.Ink;
            AccessibleName = "Claude 检查站总览与巡检画布";
            InitFonts();

            AutoGuardToggle.Width = Theme.S(136);
            AutoGuardToggle.Checked = false;
            AutoUnlockToggle.Width = Theme.S(104);
            AutoUnlockToggle.Checked = true;

            ToggleEventsBtn.Height = Theme.S(26);
            ToggleEventsBtn.Font = new Font(Theme.SansFamily, 8.5f);
            ToggleEventsBtn.Click += (s, a) => { ShowAllEvents = !ShowAllEvents; };

            Controls.AddRange(new Control[]
            {
                UnlockBtn, RestoreUnlockBtn, ManualLockBtn, CheckNowBtn,
                CalibrateBtn, ConfigureBtn, SetupBtn, FixStartupBtn, AutoGuardToggle, AutoUnlockToggle, ToggleEventsBtn
            });

            Resize += (s, a) => RecalculateLayout(false);
            MouseMove += OnCanvasMouseMove;
            MouseLeave += (s, a) =>
            {
                SetHover(-1, -1);
                if (lastTooltip != null) { tip.SetToolTip(this, null); lastTooltip = null; }
            };

            DesiredHeight = Theme.S(460);
        }

        void InitFonts()
        {
            heroTitleFont = new Font(Theme.SansFamily, 12f, FontStyle.Bold);
            cardTitleFont = new Font(Theme.SansFamily, 10f, FontStyle.Bold);
            bodyFont = new Font(Theme.SansFamily, 9f);
            smallFont = new Font(Theme.SansFamily, 8.5f);
            chipFont = new Font(Theme.SansFamily, 8.2f, FontStyle.Bold);
            layerTitleFont = new Font(Theme.SansFamily, 9.5f, FontStyle.Bold);
        }

        public void RefreshTheme()
        {
            BackColor = Theme.Bg;
            ForeColor = Theme.Ink;
            Color heroBg = GuardVisuals.HeroFillColor(animator.LockProgress, !string.IsNullOrWhiteSpace(state.PendingWarning), config.Enabled);
            AutoGuardToggle.BackColor = heroBg;
            AutoUnlockToggle.BackColor = heroBg;
            ApplyData(config, state, busy, animator);
            Invalidate(true);
        }

        public void ApplyData(NetworkGuardConfig cfg, NetworkGuardState st, bool isBusy, NetworkGuardAnimator anim)
        {
            config = cfg ?? new NetworkGuardConfig();
            state = st ?? new NetworkGuardState();
            busy = isBusy;
            if (anim != null) animator = anim;

            BuildHeroContent();
            BuildLayerInfos();
            BuildTelemetryRows();
            RebuildTimelineItems();
            SyncButtonsState();
            RecalculateLayout(false);
            Invalidate();
        }

        public void SetBusy(bool value)
        {
            if (busy == value) return;
            busy = value;
            SyncButtonsState();
            RecalculateLayout(false);
            Invalidate(heroRect);
        }

        void BuildHeroContent()
        {
            bool locked = state.Locked;
            bool configured = config.HasBaseline();
            bool warning = !locked && config.Enabled && configured && !string.IsNullOrWhiteSpace(state.PendingWarning);
            if (locked)
            {
                heroChipText = "已暂停锁死";
                int stableTarget = Math.Max(1, config.AutoUnlockStableCount);
                if (state.ConsecutiveRecoverySuccesses > 0)
                    latencyChipText = "稳定核验 " + state.ConsecutiveRecoverySuccesses + "/" + stableTarget;
                else if (state.TotalKilledConnections > 0)
                    latencyChipText = "累计切断 " + state.TotalKilledConnections + " 条";
                else
                    latencyChipText = null;
                heroTitleText = "Claude / Anthropic 相关流量已安全锁死";
                string since = GuardVisuals.FormatLocalTime(state.LockedAtUtc);
                string code = string.IsNullOrWhiteSpace(state.LockReasonCode) ? "" : ("[" + state.LockReasonCode + "] ");
                heroDetailText = code + (string.IsNullOrWhiteSpace(state.LockReason) ? "已触发安全熔断。" : state.LockReason) +
                    (string.IsNullOrEmpty(since) ? "" : "（锁死于 " + since + "）");
                if (!string.IsNullOrWhiteSpace(state.AutoUnlockStatus))
                    heroDetailText += "\r\n" + state.AutoUnlockStatus;
            }
            else if (!configured)
            {
                heroChipText = "待绑定节点";
                latencyChipText = state.ClashReachable && state.EffectivePort > 0 ? ("端口 " + state.EffectivePort) : null;
                heroTitleText = "尚未绑定代理节点 · 当前仅做只读巡检";
                heroDetailText = state.ClashReachable
                    ? "已检测到运行中的 Clash / Mihomo（127.0.0.1:" + state.EffectivePort + "）。点击「配置节点与规则」或「标定当前节点」绑定你的代理组与安全节点，即可开启异常自动锁死。"
                    : "支持 Clash Verge Rev 管道及各类 Mihomo / Clash 本地控制接口。启动你的 Clash 客户端后，点击「配置节点与规则」即可适配你的节点。";
            }
            else if (!config.Enabled)
            {
                heroChipText = "自动熔断已暂停";
                latencyChipText = state.LastLatencyMs >= 0 ? (state.LastLatencyMs + " ms") : null;
                heroTitleText = "节点基准已保存 · 自动熔断已暂停";
                string nodeLabel = string.IsNullOrWhiteSpace(config.LockedNodeName) ? "未指定节点" : ("节点「" + config.LockedNodeName + "」");
                heroDetailText = "当前基准：" + nodeLabel + (string.IsNullOrWhiteSpace(config.LockedExitIp) ? "" : (" · 出口 " + config.LockedExitIp)) +
                    "。开启右上角「实时自动熔断」后，将在波动、节点切换、出口 IP 漂移或违规直连时自动锁死。";
            }
            else if (warning)
            {
                heroChipText = "抖动快速复核中";
                latencyChipText = state.ConsecutiveProbeFailures > 0
                    ? ("异常 " + state.ConsecutiveProbeFailures + "/" + Math.Max(1, config.MaxConsecutiveFlapFailures))
                    : null;
                heroTitleText = "检测到出口网络抖动 · 正在快速复核";
                heroDetailText = state.PendingWarning;
            }
            else
            {
                heroChipText = "检查站值守中";
                latencyChipText = state.LastLatencyMs >= 0 ? (state.LastLatencyMs + " ms") : "待探测";
                string groupText = string.IsNullOrWhiteSpace(config.ManualGroupName) ? "目标代理" : ("「" + config.ManualGroupName + "」");
                heroTitleText = "Claude / Anthropic 严格锁定至 " + groupText;
                string ipText = string.IsNullOrWhiteSpace(state.LastObservedExitIp) ? "待首次探测" : state.LastObservedExitIp;
                string latText = state.LastLatencyMs >= 0 ? (" · 延迟 " + state.LastLatencyMs + " ms") : "";
                string nodeText = string.IsNullOrWhiteSpace(config.LockedNodeName) ? "安全节点" : ("「" + config.LockedNodeName + "」");
                heroDetailText = "锁定节点 " + nodeText + " · 实测出口 " + ipText + latText +
                    " · 节点漂移、出口 IP 变化或违规直连将立即触发锁死。";
            }

            string audit = GuardVisuals.FormatLocalTime(state.LastAuditUtc);
            auditTimeText = string.IsNullOrEmpty(audit) ? "待首次巡检" : ("巡检于 " + audit);
        }

        void BuildLayerInfos()
        {
            Color ok = GuardVisuals.OkInk;
            Color okBg = GuardVisuals.OkSoft;
            Color warn = GuardVisuals.WarnInk;
            Color warnBg = GuardVisuals.WarnSoft;
            Color danger = GuardVisuals.DangerInk;
            Color dangerBg = GuardVisuals.DangerSoft;
            Color muted = Theme.Muted;
            Color mutedBg = Theme.Mix(Theme.Surface, Theme.Muted, Theme.Dark ? 0.16f : 0.08f);

            int port = state.EffectivePort > 0 ? state.EffectivePort : config.ExpectedPort;
            bool isRule = string.Equals(state.ClashMode, "rule", StringComparison.OrdinalIgnoreCase);
            bool proxyOk = state.ClashReachable && !state.PortMismatch && (!config.RequireRuleMode || isRule) && port > 0;
            layers[0] = new DefenseLayerInfo
            {
                Title = "代理规则与端口",
                Badge = !state.ClashReachable ? "未连接" : (state.PortMismatch ? "端口不符" : (proxyOk ? "端口 " + port : "模式异常")),
                Detail = !state.ClashReachable
                    ? "未发现运行中的 Clash / Mihomo"
                    : ("127.0.0.1:" + port + " · " + (string.IsNullOrWhiteSpace(state.ClashMode) ? "未知模式" : state.ClashMode)),
                Tooltip = !state.ClashReachable
                    ? "请先启动 Clash Verge Rev 或其他 Mihomo / Clash 客户端，或在「配置节点与规则」中填写控制接口地址。"
                    : ("当前监听进程：" + (state.PortOwnerName ?? "未知") + "，接口：" + (state.ControllerEndpoint ?? "本地管道") + "。"),
                Ink = proxyOk ? ok : (state.ClashReachable ? warn : muted),
                BadgeFill = proxyOk ? okBg : (state.ClashReachable ? warnBg : mutedBg)
            };

            bool startupSafe = !state.StartupGuardRisk;
            bool browserHardened = state.EdgeDnsHardened || state.FirefoxPolicyLocked;
            layers[1] = new DefenseLayerInfo
            {
                Title = "自启与浏览器防护",
                Badge = !startupSafe ? "自启风险" : (state.EdgeDnsHardened && state.FirefoxPolicyLocked ? "全面加固" : "自启已控"),
                Detail = "自启 " + (startupSafe ? "安全" : "存在风险") + " · Edge DoH " + (state.EdgeDnsHardened ? "已禁" : "默认"),
                Tooltip = "持续巡检 CoworkVMService、MSIX ClaudeStartup 与启动项，同时检测 Edge DoH 及 Firefox 代理策略状态。",
                Ink = !startupSafe ? danger : (browserHardened ? ok : ok),
                BadgeFill = !startupSafe ? dangerBg : okBg,
                HighlightAlert = !startupSafe
            };

            bool hostsActive = state.HostsBlackholeActive;
            bool hostsReady = state.HostsTaskReady;
            bool hasGate = !string.IsNullOrWhiteSpace(config.GateGroupName) && state.GateGroupPresent;
            bool hasSingleReject = string.IsNullOrWhiteSpace(config.GateGroupName) && state.ManualGroupPresent && state.ManualGroupHasReject;
            string blockMode = hasGate ? "双组门控 REJECT" : (hasSingleReject ? "单组 REJECT + 断连" : "连接实时切断");
            layers[2] = new DefenseLayerInfo
            {
                Title = "异常熔断与阻断",
                Badge = state.Locked ? (hostsActive ? "黑洞阻断中" : "已熔断锁死") : (hostsReady ? "双层待命" : "Clash 待命"),
                Detail = hostsActive ? "Clash + hosts 双重阻断中" : (hostsReady ? blockMode + " + hosts" : blockMode),
                Tooltip = hostsActive
                    ? "已触发 Clash 阻断并激活系统 hosts 黑洞，Claude / Anthropic 流量已隔离。"
                    : (string.IsNullOrWhiteSpace(state.HostsSyncDetail) ? "触发锁死时自动切换代理组为 REJECT（若支持）并实时切断所有 Claude / Anthropic 活跃连接。" : state.HostsSyncDetail),
                Ink = state.Locked ? danger : (state.ClashReachable ? ok : muted),
                BadgeFill = state.Locked ? dangerBg : (state.ClashReachable ? okBg : mutedBg),
                HighlightAlert = state.Locked
            };
        }

        void BuildTelemetryRows()
        {
            Color ok = GuardVisuals.OkInk;
            Color warn = GuardVisuals.WarnInk;
            Color danger = GuardVisuals.DangerInk;

            int port = state.EffectivePort > 0 ? state.EffectivePort : config.ExpectedPort;
            string owner = string.IsNullOrWhiteSpace(state.PortOwnerName) ? "未监听" : state.PortOwnerName;
            bool portHealthy = state.ClashReachable && !state.PortMismatch && port > 0;
            telemetryRows[0] = new TelemetryRowInfo
            {
                Key = "代理核心与端口",
                Value = (state.ClashReachable ? "在线 · " : "离线 · ") + owner + (port > 0 ? " (127.0.0.1:" + port + ")" : "（未检测到端口）"),
                Tag = state.PortMismatch ? "端口不符" : (portHealthy ? "独占" : (state.ClashReachable ? "待核对" : "离线")),
                Tooltip = "控制接口：" + (string.IsNullOrWhiteSpace(state.ControllerEndpoint) ? "未连接" : state.ControllerEndpoint) +
                    "\r\n端口归属 PID: " + (state.PortOwnerPid > 0 ? state.PortOwnerPid.ToString() : "无") +
                    " · 期望进程: " + (string.IsNullOrWhiteSpace(config.ExpectedProcess) ? "自动识别 Clash/Mihomo" : config.ExpectedProcess),
                ValueInk = portHealthy ? ok : (state.ClashReachable ? warn : danger),
                DotInk = portHealthy ? ok : (state.ClashReachable ? warn : danger)
            };

            bool isRuleMode = string.Equals(state.ClashMode, "rule", StringComparison.OrdinalIgnoreCase);
            bool modeOk = !config.RequireRuleMode || isRuleMode;
            telemetryRows[1] = new TelemetryRowInfo
            {
                Key = "Clash 运行模式",
                Value = string.IsNullOrWhiteSpace(state.ClashMode) ? "—" : (isRuleMode ? "rule（规则模式 · 合规）" : state.ClashMode + (config.RequireRuleMode ? "（非 rule 模式）" : "（已放宽模式校验）")),
                Tag = string.IsNullOrWhiteSpace(state.ClashMode) ? "离线" : (modeOk ? "合规" : "异常"),
                Tooltip = "建议保持 Clash 处于 rule（规则）模式，防止全局或直连分流绕过代理策略。",
                ValueInk = string.IsNullOrWhiteSpace(state.ClashMode) ? Theme.Muted : (modeOk ? ok : danger),
                DotInk = string.IsNullOrWhiteSpace(state.ClashMode) ? Theme.Muted : (modeOk ? ok : danger)
            };

            bool hasGateCfg = !string.IsNullOrWhiteSpace(config.GateGroupName);
            bool gateMatched = hasGateCfg && state.GateGroupPresent &&
                (string.IsNullOrWhiteSpace(config.ManualGroupName) || string.Equals(state.GateCurrentTarget, config.ManualGroupName, StringComparison.Ordinal));
            telemetryRows[2] = new TelemetryRowInfo
            {
                Key = "门控策略组（可选）",
                Value = !hasGateCfg
                    ? "单组模式（直接监控目标代理组）"
                    : (!state.GateGroupPresent ? "未找到门控组「" + config.GateGroupName + "」" : (config.GateGroupName + " → " + (state.GateCurrentTarget ?? "未知"))),
                Tag = !hasGateCfg ? "单组" : (state.Locked ? "已切 REJECT" : (gateMatched ? "双组锁定" : "偏离")),
                Tooltip = hasGateCfg
                    ? "双组门控模式：所有 Claude 流量先经「" + config.GateGroupName + "」，锁死时强切 REJECT。"
                    : "单组模式无需额外修改 Clash 配置；锁死时若目标组含 REJECT 将自动切换，并实时切断活跃连接。",
                ValueInk = !hasGateCfg ? Theme.Muted : (state.Locked ? danger : (gateMatched ? ok : warn)),
                DotInk = !hasGateCfg ? Theme.Muted : (state.Locked ? danger : (gateMatched ? ok : warn))
            };

            string groupName = string.IsNullOrWhiteSpace(config.ManualGroupName) ? "未配置代理组" : config.ManualGroupName;
            string curNode = string.IsNullOrWhiteSpace(state.ManualCurrentNode) ? "—" : state.ManualCurrentNode;
            bool hasLockedNode = !string.IsNullOrWhiteSpace(config.LockedNodeName);
            bool nodeMatch = hasLockedNode && string.Equals(curNode, config.LockedNodeName, StringComparison.Ordinal);
            telemetryRows[3] = new TelemetryRowInfo
            {
                Key = "目标代理组与锁定节点",
                Value = string.IsNullOrWhiteSpace(config.ManualGroupName)
                    ? "尚未绑定（点击上方「配置节点与规则」或「标定当前节点」）"
                    : (!state.ManualGroupPresent
                        ? "未找到代理组「" + groupName + "」"
                        : (nodeMatch ? (groupName + " → " + curNode) : (groupName + " → " + curNode + (hasLockedNode ? ("  ≠  基准 " + config.LockedNodeName) : "")))),
                Tag = !hasLockedNode ? "未绑定" : (nodeMatch ? "节点一致" : (config.StrictNodeLock ? "节点偏离" : "宽松")),
                Tooltip = "代理组：" + groupName + "\r\n当前选中：" + curNode + "\r\n锁定基准：" + (hasLockedNode ? config.LockedNodeName : "未设置"),
                ValueInk = !hasLockedNode ? Theme.Muted : (nodeMatch ? ok : (config.StrictNodeLock ? danger : warn)),
                DotInk = !hasLockedNode ? Theme.Muted : (nodeMatch ? ok : (config.StrictNodeLock ? danger : warn))
            };

            string obsIp = string.IsNullOrWhiteSpace(state.LastObservedExitIp) ? "待探测" : state.LastObservedExitIp;
            bool ipKnown = !string.IsNullOrWhiteSpace(state.LastObservedExitIp);
            bool hasLockedIp = !string.IsNullOrWhiteSpace(config.LockedExitIp);
            bool ipMatch = ipKnown && hasLockedIp && string.Equals(state.LastObservedExitIp, config.LockedExitIp, StringComparison.OrdinalIgnoreCase);
            telemetryRows[4] = new TelemetryRowInfo
            {
                Key = "实测出口 IP / 锁定基准",
                Value = obsIp + (state.LastLatencyMs >= 0 ? " (" + state.LastLatencyMs + " ms)" : "") +
                    (hasLockedIp ? ("  /  基准 " + config.LockedExitIp) : "  /  未锁定出口 IP"),
                Tag = !hasLockedIp ? (ipKnown ? "仅观测" : "待测") : (ipMatch ? "IP 一致" : (ipKnown ? (config.StrictIpLock ? "IP 漂移" : "变化") : "待测")),
                Tooltip = string.IsNullOrWhiteSpace(state.LastProbeError)
                    ? ("最近探测出口 IP：" + obsIp + "\r\n锁定出口 IP：" + (hasLockedIp ? config.LockedExitIp : "未设置"))
                    : ("最近探测错误：" + state.LastProbeError),
                ValueInk = !hasLockedIp ? (ipKnown ? Theme.Ink : Theme.Muted) : (ipMatch ? ok : (ipKnown ? (config.StrictIpLock ? danger : warn) : Theme.Muted)),
                DotInk = !hasLockedIp ? (ipKnown ? ok : Theme.Muted) : (ipMatch ? ok : (ipKnown ? (config.StrictIpLock ? danger : warn) : Theme.Muted))
            };

            bool browserOk = state.EdgeDnsHardened && state.FirefoxPolicyLocked;
            telemetryRows[5] = new TelemetryRowInfo
            {
                Key = "浏览器防泄漏体检（可选）",
                Value = "Edge DoH " + (state.EdgeDnsHardened ? "已禁" : "默认") + " · Firefox 代理策略 " + (state.FirefoxPolicyLocked ? "已对齐当前端口" : "未设固定策略"),
                Tag = browserOk ? "已加固" : "可选",
                Tooltip = "只读检查 Edge 禁用内置 DoH 策略与 Firefox policies.json 是否锁定至当前代理端口，不影响核心代理守护。",
                ValueInk = browserOk ? ok : Theme.Muted,
                DotInk = browserOk ? ok : Theme.Muted
            };

            telemetryRows[6] = new TelemetryRowInfo
            {
                Key = "Claude 活跃连接 / 已切断",
                Value = state.ActiveClaudeConnections + " 条活跃连接  ·  累计已切断 " + state.TotalKilledConnections + " 条",
                Tag = state.ActiveClaudeConnections > 0 && state.Locked ? "清理中" : (state.ActiveClaudeConnections > 0 ? "受控放行" : "静默"),
                Tooltip = "实时监视 Clash 活跃连接中的 Claude / Anthropic 域名与进程链路。",
                ValueInk = Theme.Ink,
                DotInk = state.ActiveClaudeConnections > 0 && state.Locked ? danger : (state.ActiveClaudeConnections > 0 ? ok : Theme.Muted)
            };

            telemetryRows[7] = new TelemetryRowInfo
            {
                Key = "系统 hosts 应急黑洞（可选）",
                Value = state.HostsBlackholeActive
                    ? "已激活黑洞（阻断浏览器直连）"
                    : (state.HostsTaskReady ? "免 UAC 任务已就绪（触发锁死时自动启用）" : "未配置（锁死时通过 Clash 策略与断连拦截）"),
                Tag = state.HostsBlackholeActive ? "已启用" : (state.HostsTaskReady ? "待命" : "可选"),
                Tooltip = state.HostsSyncDetail ?? "可选的免 UAC 系统 hosts 黑洞；即使未安装，Clash 策略切 REJECT 与活跃连接实时切断仍完整生效。",
                ValueInk = state.HostsBlackholeActive ? danger : (state.HostsTaskReady ? ok : Theme.Muted),
                DotInk = state.HostsBlackholeActive ? danger : (state.HostsTaskReady ? ok : Theme.Muted)
            };

            bool startupRisk = state.StartupGuardRisk;
            string startupSummary = string.IsNullOrWhiteSpace(state.StartupGuardSummary)
                ? (startupRisk ? "检测到 Claude / Cowork 开机自启风险" : "CoworkVMService 已禁用 · 无外部 Claude 自启项")
                : state.StartupGuardSummary;
            telemetryRows[8] = new TelemetryRowInfo
            {
                Key = "Claude / Cowork 防自启",
                Value = startupSummary,
                Tag = startupRisk ? "存在自启风险" : "已安全控制",
                Tooltip = string.IsNullOrWhiteSpace(state.StartupGuardDetail)
                    ? "定时核查 CoworkVMService、MSIX ClaudeStartup、注册表 Run 与启动目录（自动忽略 claude-switch 自身），防止代理未启动时 Claude 自行联网。"
                    : state.StartupGuardDetail,
                ValueInk = startupRisk ? danger : ok,
                DotInk = startupRisk ? danger : ok
            };
        }

        void RebuildTimelineItems()
        {
            timelineEvents.Clear();
            var events = state.Events ?? new List<NetworkGuardEvent>();

            if (events.Count == 0)
            {
                eventsSummaryText = "就绪监听";
                timelineEvents.Add(new TimelineEventInfo
                {
                    Time = DateTime.Now.ToString("HH:mm:ss"),
                    Tag = "信息",
                    Message = "检查站已启动，正在持续监控 Clash 规则、节点一致性、活跃连接与出口 IP 稳定性。",
                    Ink = GuardVisuals.OkInk,
                    TagFill = GuardVisuals.OkSoft
                });
            }
            else
            {
                int limit = showAllEvents ? Math.Min(events.Count, DefaultVisibleEvents) : Math.Min(events.Count, CollapsedVisibleEvents);
                eventsSummaryText = "共 " + events.Count + " 条 · 显示最近 " + limit + " 条";
                for (int i = 0; i < limit; i++)
                {
                    NetworkGuardEvent ev = events[i];
                    string lvl = (ev.Level ?? "info").ToLowerInvariant();
                    Color ink = lvl == "lock" ? GuardVisuals.DangerInk :
                                lvl == "unlock" ? GuardVisuals.OkInk :
                                lvl == "warn" ? GuardVisuals.WarnInk : Theme.Muted;
                    Color fill = lvl == "lock" ? GuardVisuals.DangerSoft :
                                 lvl == "unlock" ? GuardVisuals.OkSoft :
                                 lvl == "warn" ? GuardVisuals.WarnSoft : Theme.Mix(Theme.Surface, Theme.Muted, Theme.Dark ? 0.16f : 0.08f);
                    string tag = lvl == "lock" ? "锁死" : lvl == "unlock" ? "解锁" : lvl == "warn" ? "预警" : "信息";
                    string time = GuardVisuals.FormatLocalTime(ev.TimeUtc);
                    if (string.IsNullOrEmpty(time)) time = "--:--:--";

                    timelineEvents.Add(new TimelineEventInfo
                    {
                        Time = time,
                        Tag = tag,
                        Message = ev.Message ?? string.Empty,
                        Ink = ink,
                        TagFill = fill,
                        IsLock = lvl == "lock"
                    });
                }
            }

            bool hasMore = events.Count > CollapsedVisibleEvents;
            ToggleEventsBtn.Visible = hasMore;
            if (hasMore)
                ToggleEventsBtn.Text = showAllEvents ? "收起记录" : "展开最近 " + Math.Min(events.Count, DefaultVisibleEvents) + " 条";
        }

        bool ShowUnlockButton { get { return state.Locked; } }
        bool ShowRestoreUnlockButton
        {
            get
            {
                return state.Locked &&
                    !string.IsNullOrWhiteSpace(config.ManualGroupName) &&
                    !string.IsNullOrWhiteSpace(config.LockedNodeName) &&
                    !string.Equals(state.ManualCurrentNode, config.LockedNodeName, StringComparison.Ordinal);
            }
        }
        bool ShowManualLockButton { get { return !state.Locked && config.HasBaseline(); } }
        bool ShowCalibrateButton { get { return !state.Locked; } }
        bool ShowSetupBanner { get { return !state.Locked && !config.HasBaseline(); } }
        bool ShowFixStartupButton { get { return state.StartupGuardRisk; } }
        bool ShowToggleEventsButton { get { return state.Events != null && state.Events.Count > CollapsedVisibleEvents; } }

        internal HashSet<Control> HiddenChildren()
        {
            var set = new HashSet<Control>();
            if (!ShowUnlockButton) set.Add(UnlockBtn);
            if (!ShowRestoreUnlockButton) set.Add(RestoreUnlockBtn);
            if (!ShowManualLockButton) set.Add(ManualLockBtn);
            if (!ShowCalibrateButton) set.Add(CalibrateBtn);
            if (!ShowSetupBanner) set.Add(SetupBtn);
            if (!ShowFixStartupButton) set.Add(FixStartupBtn);
            if (!ShowToggleEventsButton) set.Add(ToggleEventsBtn);
            return set;
        }

        public void SyncButtonSurfaces()
        {
            bool locked = state.Locked;
            Color heroBg = GuardVisuals.HeroFillColor(animator.LockProgress, !locked && config.Enabled && !string.IsNullOrWhiteSpace(state.PendingWarning), config.Enabled);
            SetToggleSurface(AutoGuardToggle, heroBg);
            SetToggleSurface(AutoUnlockToggle, heroBg);
            SetPillSurface(UnlockBtn, heroBg);
            SetPillSurface(RestoreUnlockBtn, heroBg);
            SetPillSurface(ManualLockBtn, heroBg);
            SetPillSurface(CheckNowBtn, heroBg);
            SetPillSurface(CalibrateBtn, heroBg);
            SetPillSurface(ConfigureBtn, heroBg);
            SetPillSurface(SetupBtn, GuardVisuals.WarnSoft);
            SetPillSurface(FixStartupBtn, GuardVisuals.DangerSoft);
            SetPillSurface(ToggleEventsBtn, Theme.Surface);
        }

        static void SetPillSurface(Pill pill, Color c)
        {
            if (pill.SurfaceColor != c) { pill.SurfaceColor = c; pill.Invalidate(); }
        }

        static void SetToggleSurface(Toggle toggle, Color c)
        {
            if (toggle.SurfaceColor != c) { toggle.SurfaceColor = c; toggle.Invalidate(); }
        }

        void SyncButtonsState()
        {
            UnlockBtn.Visible = ShowUnlockButton;
            RestoreUnlockBtn.Visible = ShowRestoreUnlockButton;
            ManualLockBtn.Visible = ShowManualLockButton;
            CalibrateBtn.Visible = ShowCalibrateButton;
            ConfigureBtn.Visible = true;
            SetupBtn.Visible = ShowSetupBanner;
            FixStartupBtn.Visible = ShowFixStartupButton;
            ToggleEventsBtn.Visible = ShowToggleEventsButton;

            UnlockBtn.Enabled = !busy;
            RestoreUnlockBtn.Enabled = !busy;
            ManualLockBtn.Enabled = !busy;
            CheckNowBtn.Enabled = !busy;
            CalibrateBtn.Enabled = !busy;
            ConfigureBtn.Enabled = !busy;
            SetupBtn.Enabled = !busy;
            FixStartupBtn.Enabled = !busy;
            CheckNowBtn.Text = busy ? "检测中…" : "立即检测";

            SyncButtonSurfaces();
        }

        public void RecalculateLayout(bool notifyHeight)
        {
            int w = Math.Max(Theme.S(360), Width);
            int pad = Theme.S(16);
            int gap = Theme.S(12);
            int innerW = Math.Max(Theme.S(260), w - pad * 2);
            int y = Theme.S(2);

            using (var bmp = new Bitmap(1, 1))
            using (var g = Graphics.FromImage(bmp))
            {
                // 1. Hero Shield Card
                int shieldSize = Theme.S(66);
                int heroPad = Theme.S(16);
                int textLeft = heroPad + shieldSize + Theme.S(16);
                int guardToggleW = Theme.S(136);
                int unlockToggleW = Theme.S(104);
                int toggleGap = Theme.S(8);
                int toggleH = Theme.S(26);
                int togglesTotalW = guardToggleW + toggleGap + unlockToggleW;
                bool togglesInline = (w - heroPad - togglesTotalW - Theme.S(10)) >= textLeft + Theme.S(210);
                int topRowRight = togglesInline ? (w - heroPad - togglesTotalW - Theme.S(10)) : (w - heroPad);
                int textW = Math.Max(Theme.S(180), w - textLeft - heroPad);
                bool togglesTwoRows = !togglesInline && (unlockToggleW + toggleGap + guardToggleW > w - heroPad - textLeft);

                int titleH = Math.Max(Theme.S(24), heroTitleFont.Height + Theme.S(2));
                int detailH = Math.Max(Theme.S(22), TextRenderer.MeasureText(g, heroDetailText, bodyFont,
                    new Size(textW, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height + Theme.S(2));

                int heroTopRowY = y + Theme.S(16);
                int toggleStackH = togglesInline ? 0 : (togglesTwoRows ? (toggleH * 2 + Theme.S(4) + Theme.S(6)) : (toggleH + Theme.S(6)));
                int heroTitleY = heroTopRowY + Theme.S(28) + toggleStackH;
                int heroDetailY = heroTitleY + titleH + Theme.S(5);

                // Arrange action buttons with automatic wrap if narrow.
                int btnY = Math.Max(y + heroPad + shieldSize + Theme.S(8), heroDetailY + detailH + Theme.S(14));
                int btnH = Theme.S(32);
                int btnGapX = Theme.S(8);
                int btnGapY = Theme.S(6);
                int bx = textLeft;
                int maxRight = w - heroPad;

                var activeBtns = new List<KeyValuePair<Pill, int>>();
                if (ShowUnlockButton) activeBtns.Add(new KeyValuePair<Pill, int>(UnlockBtn, Theme.S(108)));
                if (ShowRestoreUnlockButton) activeBtns.Add(new KeyValuePair<Pill, int>(RestoreUnlockBtn, Theme.S(130)));
                if (ShowManualLockButton) activeBtns.Add(new KeyValuePair<Pill, int>(ManualLockBtn, Theme.S(116)));
                activeBtns.Add(new KeyValuePair<Pill, int>(CheckNowBtn, Theme.S(88)));
                activeBtns.Add(new KeyValuePair<Pill, int>(ConfigureBtn, Theme.S(120)));
                if (ShowCalibrateButton) activeBtns.Add(new KeyValuePair<Pill, int>(CalibrateBtn, Theme.S(106)));

                int maxBtnBottom = btnY + btnH;
                for (int i = 0; i < activeBtns.Count; i++)
                {
                    Pill btn = activeBtns[i].Key;
                    int bw = activeBtns[i].Value;
                    if (bx > textLeft && bx + bw > maxRight)
                    {
                        bx = textLeft;
                        btnY += btnH + btnGapY;
                    }
                    SetBoundsIfNeeded(btn, bx, btnY, bw, btnH);
                    bx += bw + btnGapX;
                    maxBtnBottom = btnY + btnH;
                }

                int laneTop = maxBtnBottom + Theme.S(12);
                int laneH = Theme.S(64);
                checkpointLaneRect = new Rectangle(heroPad, laneTop, w - heroPad * 2, laneH);
                int heroH = (checkpointLaneRect.Bottom + heroPad) - y;
                heroRect = new Rectangle(0, y, w - 1, heroH);
                heroShieldSlot = new Rectangle(heroPad, y + Theme.S(18), shieldSize, shieldSize);
                heroTextBounds = new Rectangle(textLeft, heroTopRowY, Math.Max(0, topRowRight - textLeft), Theme.S(22));
                heroTitleBounds = new Rectangle(textLeft, heroTitleY, textW, titleH);
                heroDetailBounds = new Rectangle(textLeft, heroDetailY, textW, detailH);
                if (togglesInline)
                {
                    int guardX = w - heroPad - guardToggleW;
                    int unlockX = guardX - toggleGap - unlockToggleW;
                    SetBoundsIfNeeded(AutoUnlockToggle, unlockX, heroTopRowY - Theme.S(2), unlockToggleW, toggleH);
                    SetBoundsIfNeeded(AutoGuardToggle, guardX, heroTopRowY - Theme.S(2), guardToggleW, toggleH);
                }
                else if (!togglesTwoRows)
                {
                    int toggleRowY = heroTopRowY + Theme.S(26);
                    SetBoundsIfNeeded(AutoUnlockToggle, textLeft, toggleRowY, unlockToggleW, toggleH);
                    SetBoundsIfNeeded(AutoGuardToggle, textLeft + unlockToggleW + toggleGap, toggleRowY, guardToggleW, toggleH);
                }
                else
                {
                    int toggleRowY = heroTopRowY + Theme.S(26);
                    int availRowW = Math.Max(Theme.S(80), maxRight - textLeft);
                    SetBoundsIfNeeded(AutoUnlockToggle, textLeft, toggleRowY, Math.Min(unlockToggleW, availRowW), toggleH);
                    SetBoundsIfNeeded(AutoGuardToggle, textLeft, toggleRowY + toggleH + Theme.S(4), Math.Min(guardToggleW, availRowW), toggleH);
                }

                y = heroRect.Bottom + gap;

                // 2. Conditional First-Run Node Setup Banner
                if (ShowSetupBanner)
                {
                    int setupBtnW = Theme.S(132);
                    int setupBtnH = Theme.S(34);
                    int setupTextLeft = Theme.S(58);
                    int setupTextW = Math.Max(Theme.S(140), w - setupTextLeft - setupBtnW - heroPad * 2);
                    string setupDesc = "选择你自己的 Clash / Mihomo 代理组与固定节点，并探测出口 IP。支持 Clash Verge Rev 管道或任意本地控制端口（单组或双组门控均可）。";
                    int setupTextH = TextRenderer.MeasureText(g, setupDesc, smallFont, new Size(setupTextW, 0),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height;
                    int setupH = Math.Max(Theme.S(76), Theme.S(38) + setupTextH + Theme.S(14));
                    setupRect = new Rectangle(0, y, w - 1, setupH);
                    setupTextBounds = new Rectangle(setupTextLeft, y + Theme.S(12), setupTextW, setupH - Theme.S(22));
                    SetBoundsIfNeeded(SetupBtn, w - heroPad - setupBtnW, y + (setupH - setupBtnH) / 2, setupBtnW, setupBtnH);
                    y = setupRect.Bottom + gap;
                }
                else
                {
                    setupRect = Rectangle.Empty;
                }

                // 2b. Conditional Claude / Cowork Autostart Risk Banner
                if (state.StartupGuardRisk)
                {
                    int fixBtnW = Theme.S(136);
                    int fixBtnH = Theme.S(34);
                    int fixTextLeft = Theme.S(58);
                    int fixTextW = Math.Max(Theme.S(140), w - fixTextLeft - fixBtnW - heroPad * 2);
                    string fixDesc = (string.IsNullOrWhiteSpace(state.StartupGuardSummary)
                        ? "检测到 CoworkVMService 或 Claude 自启动未被完全禁止。"
                        : state.StartupGuardSummary) + " 点击右侧按钮可通过管理员权限彻底禁用，防止开机自动拉起暴露位置。";
                    int fixTextH = TextRenderer.MeasureText(g, fixDesc, smallFont, new Size(fixTextW, 0),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height;
                    int fixH = Math.Max(Theme.S(76), Theme.S(38) + fixTextH + Theme.S(14));
                    startupAlertRect = new Rectangle(0, y, w - 1, fixH);
                    startupAlertTextBounds = new Rectangle(fixTextLeft, y + Theme.S(12), fixTextW, fixH - Theme.S(22));
                    SetBoundsIfNeeded(FixStartupBtn, w - heroPad - fixBtnW, y + (fixH - fixBtnH) / 2, fixBtnW, fixBtnH);
                    y = startupAlertRect.Bottom + gap;
                }
                else
                {
                    startupAlertRect = Rectangle.Empty;
                }

                // 3. Three-Layer Defense Trio Card
                int layerCardHeaderH = Theme.S(40);
                int trioGap = Theme.S(10);
                int colW = Math.Max(Theme.S(90), (innerW - trioGap * 2) / 3);
                int trioH = Math.Max(Theme.S(86), smallFont.Height * 2 + layerTitleFont.Height + Theme.S(34));
                int layersTotalH = layerCardHeaderH + trioH + Theme.S(14);
                layersRect = new Rectangle(0, y, w - 1, layersTotalH);
                for (int i = 0; i < 3; i++)
                {
                    int lx = pad + i * (colW + trioGap);
                    int lw = (i == 2) ? Math.Max(colW, pad + innerW - lx) : colW;
                    layerRects[i] = new Rectangle(lx, y + layerCardHeaderH, lw, trioH);
                }
                y = layersRect.Bottom + gap;

                // 4. Real-time Telemetry Card
                int metricsHeaderH = Theme.S(44);
                int rowH = Math.Max(Theme.S(30), bodyFont.Height + Theme.S(12));
                int metricsTotalH = metricsHeaderH + telemetryRows.Length * rowH + Theme.S(10);
                metricsRect = new Rectangle(0, y, w - 1, metricsTotalH);
                for (int i = 0; i < telemetryRows.Length; i++)
                {
                    metricRowRects[i] = new Rectangle(pad, y + metricsHeaderH + i * rowH, innerW, rowH);
                }
                y = metricsRect.Bottom + gap;

                // 5. Event Timeline Card
                int tlHeaderH = Theme.S(44);
                int tlTextLeft = pad + Theme.S(124);
                int tlTextW = Math.Max(Theme.S(140), w - pad - tlTextLeft);
                int tlY = y + tlHeaderH;
                for (int i = 0; i < timelineEvents.Count; i++)
                {
                    TimelineEventInfo item = timelineEvents[i];
                    int msgH = Math.Max(bodyFont.Height + Theme.S(2), TextRenderer.MeasureText(g, item.Message, bodyFont,
                        new Size(tlTextW, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height + Theme.S(2));
                    int itemH = Math.Max(Theme.S(34), msgH + Theme.S(12));
                    item.RowBounds = new Rectangle(pad, tlY, innerW, itemH);
                    item.TextBounds = new Rectangle(tlTextLeft, tlY + Theme.S(6), tlTextW, msgH);
                    tlY += itemH;
                }

                if (ShowToggleEventsButton)
                {
                    int tbW = Theme.S(148);
                    SetBoundsIfNeeded(ToggleEventsBtn, w - pad - tbW, y + Theme.S(9), tbW, Theme.S(26));
                }

                int timelineTotalH = Math.Max(Theme.S(90), tlY - y + Theme.S(10));
                timelineRect = new Rectangle(0, y, w - 1, timelineTotalH);
                y = timelineRect.Bottom + Theme.S(8);
            }

            if (DesiredHeight != y)
            {
                DesiredHeight = y;
                if (notifyHeight)
                {
                    var h = LayoutHeightChanged;
                    if (h != null) h(this, EventArgs.Empty);
                }
            }
        }

        static void SetBoundsIfNeeded(Control c, int x, int y, int w, int h)
        {
            if (c.Left != x || c.Top != y || c.Width != w || c.Height != h)
                c.SetBounds(x, y, w, h);
        }

        void OnCanvasMouseMove(object sender, MouseEventArgs e)
        {
            int nextLayer = -1;
            for (int i = 0; i < 3; i++)
            {
                if (layerRects[i].Contains(e.Location)) { nextLayer = i; break; }
            }

            int nextMetric = -1;
            if (nextLayer < 0)
            {
                for (int i = 0; i < metricRowRects.Length; i++)
                {
                    if (metricRowRects[i].Contains(e.Location)) { nextMetric = i; break; }
                }
            }

            SetHover(nextLayer, nextMetric);

            string nextTip = nextLayer >= 0 && layers[nextLayer] != null ? layers[nextLayer].Tooltip
                : (nextMetric >= 0 && telemetryRows[nextMetric] != null ? telemetryRows[nextMetric].Tooltip : null);
            if (lastTooltip != nextTip)
            {
                lastTooltip = nextTip;
                tip.SetToolTip(this, nextTip);
            }
        }

        void SetHover(int layerIndex, int metricIndex)
        {
            if (hoverLayer == layerIndex && hoverMetric == metricIndex) return;
            if (hoverLayer >= 0) Invalidate(layerRects[hoverLayer]);
            if (hoverMetric >= 0) Invalidate(metricRowRects[hoverMetric]);
            hoverLayer = layerIndex;
            hoverMetric = metricIndex;
            if (hoverLayer >= 0) Invalidate(layerRects[hoverLayer]);
            if (hoverMetric >= 0) Invalidate(metricRowRects[hoverMetric]);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.Clear(Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            Rectangle clip = e.ClipRectangle;

            if (clip.IntersectsWith(heroRect)) DrawHeroCard(g);
            if (!setupRect.IsEmpty && clip.IntersectsWith(setupRect)) DrawSetupCard(g);
            if (!startupAlertRect.IsEmpty && clip.IntersectsWith(startupAlertRect)) DrawStartupAlertCard(g);
            if (clip.IntersectsWith(layersRect)) DrawDefenseLayersCard(g);
            if (clip.IntersectsWith(metricsRect)) DrawTelemetryCard(g);
            if (clip.IntersectsWith(timelineRect)) DrawTimelineCard(g, clip);
        }

        void DrawHeroCard(Graphics g)
        {
            bool locked = state.Locked;
            bool warning = !locked && config.Enabled && !string.IsNullOrWhiteSpace(state.PendingWarning);
            float lp = animator.LockProgress;
            Color accent = GuardVisuals.StateAccentColor(lp, warning, config.Enabled);
            Color fill = GuardVisuals.HeroFillColor(lp, warning, config.Enabled);
            Color border = Theme.Mix(Theme.Line, accent, lp > 0.35f ? 0.65f : (config.Enabled ? 0.35f : 0.1f));

            var cardF = new RectangleF(heroRect.X + 0.5f, heroRect.Y + 0.5f, heroRect.Width - 1f, heroRect.Height - 1f);
            GuardVisuals.DrawCardShell(g, cardF, fill, border, lp > 0.35f ? 1.4f : 1f, Theme.S(12));
            GuardVisuals.DrawShimmerStrip(g, cardF, Theme.S(12), accent, animator.PulseTime, locked || lp > 0.15f);

            var shieldF = new RectangleF(heroShieldSlot.X, heroShieldSlot.Y, heroShieldSlot.Width, heroShieldSlot.Height);
            GuardVisuals.DrawAnimatedShield(g, shieldF, animator, locked, warning, config.Enabled);

            float dotPulse = config.Enabled || locked
                ? 0.5f + 0.5f * (float)Math.Sin(animator.PulseTime * (locked ? 3.2f : 2.4f))
                : 0f;
            Color chipBg = Theme.Mix(Theme.Surface, accent, Theme.Dark ? 0.24f : 0.14f);
            int chipW = GuardVisuals.DrawStatusChip(g, heroTextBounds.X, heroTextBounds.Y, Theme.S(22),
                heroChipText, chipFont, accent, chipBg, true, dotPulse);

            if (!string.IsNullOrEmpty(latencyChipText))
            {
                int lx = heroTextBounds.X + chipW + Theme.S(8);
                int avail = heroTextBounds.Right - lx;
                int chip2W = GuardVisuals.MeasureChipWidth(g, latencyChipText, smallFont, false);
                if (chip2W <= avail)
                {
                    Color lInk = locked ? GuardVisuals.DangerInk : Theme.Muted;
                    Color lBg = Theme.Mix(Theme.Surface, lInk, Theme.Dark ? 0.14f : 0.08f);
                    GuardVisuals.DrawStatusChip(g, lx, heroTextBounds.Y, Theme.S(22), latencyChipText, smallFont, lInk, lBg, false, 0f);
                }
            }

            Color titleInk = lp > 0.45f ? GuardVisuals.DangerInk : (warning ? GuardVisuals.WarnInk : Theme.Ink);
            TextRenderer.DrawText(g, heroTitleText, heroTitleFont, heroTitleBounds, titleInk,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter);

            TextRenderer.DrawText(g, heroDetailText, bodyFont, heroDetailBounds,
                locked || warning ? Theme.Ink : Theme.Muted,
                TextFormatFlags.NoPadding | TextFormatFlags.WordBreak);

            DrawCheckpointLane(g, locked, warning);
        }

        void DrawCheckpointLane(Graphics g, bool locked, bool warning)
        {
            Rectangle lane = checkpointLaneRect;
            if (lane.Width < Theme.S(120) || lane.Height < Theme.S(40)) return;

            Color accent = GuardVisuals.StateAccentColor(animator.LockProgress, warning, config.Enabled);
            Color laneFill = Theme.Mix(Theme.Bg, Theme.Surface, 0.55f);
            Color laneBorder = Theme.Mix(Theme.Line, accent, 0.18f);
            var laneF = new RectangleF(lane.X + 0.5f, lane.Y + 0.5f, lane.Width - 1f, lane.Height - 1f);

            using (GraphicsPath lanePath = Theme.Round(laneF, Theme.S(9)))
            {
                using (var fb = new SolidBrush(laneFill)) g.FillPath(fb, lanePath);
                using (var bp = new Pen(laneBorder, 1f)) g.DrawPath(bp, lanePath);

                GraphicsState laneSave = g.Save();
                g.SetClip(lanePath);

                int groundY = lane.Bottom - Theme.S(12);
                using (var gp = new Pen(Theme.Line, 1f))
                    g.DrawLine(gp, lane.X + Theme.S(8), groundY, lane.Right - Theme.S(8), groundY);

                Color dashColor = Theme.Mix(Theme.Line, Theme.Muted, 0.3f);
                int dashW = Theme.S(8);
                int dashStep = Theme.S(18);
                int dashY = groundY + Theme.S(5);
                using (var db = new SolidBrush(dashColor))
                {
                    for (int dx = lane.X + Theme.S(12); dx + dashW <= lane.Right - Theme.S(12); dx += dashStep)
                        g.FillRectangle(db, dx, dashY, dashW, 1);
                }

                bool wide = lane.Width >= Theme.S(520);
                int leftReserve = wide ? Theme.S(150) : Theme.S(12);
                int rightReserve = wide ? Theme.S(84) : Theme.S(12);

                if (wide)
                {
                    int labelX = lane.X + Theme.S(12);
                    int labelW = leftReserve - Theme.S(16);
                    int titleH = layerTitleFont.Height + Theme.S(2);
                    int titleY = lane.Y + Theme.S(10);
                    TextRenderer.DrawText(g, "检查站", layerTitleFont,
                        new Rectangle(labelX, titleY, labelW, titleH), Theme.Ink,
                        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

                    string subStatus = locked ? "哨兵已拉闸 · 全部拦截"
                        : (warning ? "复核中 · 哨兵握闸待命"
                        : (!config.Enabled ? "巡查暂停 · 茶歇中" : "警官巡查 · 哨兵守闸"));
                    TextRenderer.DrawText(g, subStatus, smallFont,
                        new Rectangle(labelX, titleY + titleH + Theme.S(2), labelW, smallFont.Height + Theme.S(2)),
                        Theme.Muted, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

                    string chipText = locked ? "落杆" : (warning ? "复核" : (!config.Enabled ? "暂停" : "放行"));
                    Color chipInk = locked ? GuardVisuals.DangerInk
                        : (warning ? GuardVisuals.WarnInk
                        : (!config.Enabled ? Theme.Muted : GuardVisuals.OkInk));
                    Color chipBg = locked ? GuardVisuals.DangerSoft
                        : (warning ? GuardVisuals.WarnSoft
                        : (!config.Enabled ? Theme.Mix(Theme.Surface, Theme.Muted, Theme.Dark ? 0.16f : 0.08f) : GuardVisuals.OkSoft));
                    int chipH = Theme.S(22);
                    int chipW = GuardVisuals.MeasureChipWidth(g, chipText, smallFont, true);
                    int chipX = lane.Right - Theme.S(12) - chipW;
                    int chipY = lane.Y + (lane.Height - chipH) / 2;
                    float chipHalo = locked || warning ? (0.5f + 0.5f * (float)Math.Sin(animator.PulseTime * 4f)) : 0f;
                    GuardVisuals.DrawStatusChip(g, chipX, chipY, chipH, chipText, smallFont, chipInk, chipBg, true, chipHalo);
                }

                int centerX = lane.X + leftReserve + (lane.Width - leftReserve - rightReserve) / 2;
                int boothW = Theme.S(26);
                int boothLeft = centerX - boothW / 2;
                int boothRight = boothLeft + boothW;

                // Draw booth, left-wall pull-lever switch, and right-side barrier arm in 96-DPI pixel units matching PetScene.Sprite.
                float s = Theme.Dpi / 96f;
                GraphicsState boothSave = g.Save();
                g.TranslateTransform(boothLeft, groundY - Theme.S(30));
                g.ScaleTransform(s, s);

                // Left-wall lever switch box & rotating pull handle.
                using (var swBox = new SolidBrush(Theme.Muted)) g.FillRectangle(swBox, -6f, 13f, 5f, 8f);
                using (var swBorder = new Pen(Theme.Line, 0.8f)) g.DrawRectangle(swBorder, -6f, 13f, 5f, 8f);
                GraphicsState leverSave = g.Save();
                g.TranslateTransform(-3.5f, 17f);
                g.RotateTransform(-120f - 120f * animator.LockProgress);
                using (var leverArm = new SolidBrush(Color.FromArgb(58, 62, 68))) g.FillRectangle(leverArm, 0f, -1f, 8f, 2f);
                using (var leverKnob = new SolidBrush(GuardVisuals.DangerInk)) g.FillEllipse(leverKnob, 6.5f, -2f, 4f, 4f);
                g.Restore(leverSave);

                Color lightColor;
                if (locked)
                {
                    int alpha = (int)(140 + 115 * (0.5 + 0.5 * Math.Sin(animator.PulseTime * 8.0)));
                    lightColor = Color.FromArgb(alpha, GuardVisuals.DangerInk);
                }
                else if (warning)
                {
                    lightColor = Math.Sin(animator.PulseTime * 6.0) > 0
                        ? GuardVisuals.WarnInk
                        : Theme.Mix(GuardVisuals.WarnInk, Theme.Surface, 0.5f);
                }
                else if (!config.Enabled)
                {
                    lightColor = Theme.Muted;
                }
                else
                {
                    lightColor = GuardVisuals.OkInk;
                }

                using (var lb = new SolidBrush(lightColor)) g.FillRectangle(lb, 10f, -4f, 6f, 4f);
                using (var ab = new SolidBrush(accent)) g.FillRectangle(ab, -2f, 0f, 30f, 4f);
                using (var sb = new SolidBrush(Theme.Surface)) g.FillRectangle(sb, 0f, 4f, 26f, 26f);
                using (var lp = new Pen(Theme.Line, 1f)) g.DrawRectangle(lp, 0.5f, 4.5f, 25f, 25f);
                using (var wb = new SolidBrush(Theme.Mix(Theme.Surface, Theme.Accent, 0.18f))) g.FillRectangle(wb, 5f, 9f, 16f, 8f);

                // Barrier post & rotating boom arm.
                using (var pb = new SolidBrush(Theme.Muted)) g.FillRectangle(pb, 25f, 15f, 4f, 15f);
                g.TranslateTransform(26f, 16f);
                float angle = -48f + 48f * animator.LockProgress;
                g.RotateTransform(angle);
                for (int seg = 0; seg < 6; seg++)
                {
                    Color segCol = (seg % 2 == 0) ? GuardVisuals.DangerInk : Theme.Surface;
                    using (var segB = new SolidBrush(segCol))
                        g.FillRectangle(segB, seg * 8f, -2f, 8f, 4f);
                }
                using (var armBorder = new Pen(Theme.Line, 0.8f))
                    g.DrawRectangle(armBorder, 0f, -2f, 48f, 4f);
                using (var pivotB = new SolidBrush(Theme.Muted))
                    g.FillEllipse(pivotB, -2.5f, -2.5f, 5f, 5f);

                g.Restore(boothSave);

                // Armed soldier sentry standing guard at the booth lever + two police officers patrolling left and right zones.
                int spriteW = Theme.S(34);
                int spriteY = groundY - Theme.S(33);
                float pulse = animator.PulseTime;
                int frame = (int)(pulse * 25f);

                int soldierX = boothLeft - Theme.S(42);
                if (soldierX >= lane.X + Theme.S(4))
                {
                    PetState soldierState;
                    bool soldierFaceLeft;
                    if (locked)
                    {
                        soldierState = PetState.Alarm;
                        soldierFaceLeft = false;
                    }
                    else if (warning)
                    {
                        soldierState = PetState.Waiting;
                        soldierFaceLeft = false;
                    }
                    else if (!config.Enabled)
                    {
                        soldierState = PetState.Resting;
                        soldierFaceLeft = true;
                    }
                    else
                    {
                        soldierState = PetState.Waiting;
                        soldierFaceLeft = true;
                    }
                    PetScene.Sprite(g, soldierX, spriteY, soldierState, frame, soldierFaceLeft, null, PetOutfit.Soldier);
                }

                int leftZoneL = lane.X + leftReserve;
                int leftZoneR = soldierX - Theme.S(10);
                int leftZoneW = leftZoneR - leftZoneL;
                if (leftZoneW >= spriteW)
                {
                    float px;
                    bool faceLeft;
                    PetState pst;
                    if (locked)
                    {
                        px = leftZoneR - spriteW;
                        faceLeft = false;
                        pst = PetState.Alarm;
                    }
                    else if (!config.Enabled)
                    {
                        px = leftZoneL + (leftZoneW - spriteW) * 0.5f;
                        faceLeft = false;
                        pst = PetState.Resting;
                    }
                    else
                    {
                        float t = warning ? pulse * 1.6f : pulse;
                        float phase = (t / 9f) % 1f;
                        if (phase < 0f) phase += 1f;
                        float u = phase < 0.5f ? phase * 2f : 2f - phase * 2f;
                        px = leftZoneL + u * (leftZoneW - spriteW);
                        faceLeft = phase >= 0.5f;
                        pst = PetState.Walking;
                    }
                    PetScene.Sprite(g, px, spriteY, pst, frame, faceLeft, null, PetOutfit.Police);
                }

                int rightZoneL = boothRight + Theme.S(54);
                int rightZoneR = lane.Right - rightReserve;
                int rightZoneW = rightZoneR - rightZoneL;
                if (rightZoneW >= spriteW)
                {
                    float sx;
                    bool faceLeft;
                    PetState sst;
                    if (locked)
                    {
                        sx = rightZoneL;
                        faceLeft = true;
                        sst = PetState.Alarm;
                    }
                    else if (!config.Enabled)
                    {
                        sx = rightZoneL + (rightZoneW - spriteW) * 0.5f;
                        faceLeft = true;
                        sst = PetState.Resting;
                    }
                    else
                    {
                        float t = warning ? pulse * 1.6f : pulse;
                        float phase = (t / 10f + 0.25f) % 1f;
                        if (phase < 0f) phase += 1f;
                        float u = phase < 0.5f ? phase * 2f : 2f - phase * 2f;
                        sx = rightZoneL + u * (rightZoneW - spriteW);
                        faceLeft = phase >= 0.5f;
                        sst = PetState.Walking;
                    }
                    PetScene.Sprite(g, sx, spriteY, sst, frame, faceLeft, null, PetOutfit.Police);
                }

                g.Restore(laneSave);
            }
        }

        void DrawSetupCard(Graphics g)
        {
            var cardF = new RectangleF(setupRect.X + 0.5f, setupRect.Y + 0.5f, setupRect.Width - 1f, setupRect.Height - 1f);
            GuardVisuals.DrawCardShell(g, cardF, GuardVisuals.WarnSoft, Theme.Accent, 1.2f, Theme.S(12));

            int iconSize = Theme.S(30);
            var iconBox = new RectangleF(Theme.S(16), setupRect.Y + (setupRect.Height - iconSize) / 2f, iconSize, iconSize);
            using (GraphicsPath round = Theme.Round(iconBox, Theme.S(8)))
            {
                using (var b = new SolidBrush(Theme.Mix(Theme.Surface, Theme.Accent, Theme.Dark ? 0.25f : 0.14f)))
                    g.FillPath(b, round);
            }
            GuardVisuals.DrawLayerGlyph(g, new RectangleF(iconBox.X + Theme.S(5), iconBox.Y + Theme.S(5), Theme.S(20), Theme.S(20)), 0, Theme.Accent);

            int titleH = layerTitleFont.Height + Theme.S(2);
            TextRenderer.DrawText(g, "首次使用检查站：绑定你的 Clash 节点", layerTitleFont,
                new Rectangle(setupTextBounds.X, setupTextBounds.Y, setupTextBounds.Width, titleH),
                Theme.Ink, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

            string setupDesc = "选择你自己的 Clash / Mihomo 代理组与固定节点，并探测出口 IP。支持 Clash Verge Rev 管道或任意本地控制端口（单组或双组门控均可）。";
            TextRenderer.DrawText(g, setupDesc, smallFont,
                new Rectangle(setupTextBounds.X, setupTextBounds.Y + titleH + Theme.S(3), setupTextBounds.Width, Math.Max(0, setupTextBounds.Height - titleH - Theme.S(3))),
                Theme.Muted, TextFormatFlags.NoPadding | TextFormatFlags.WordBreak);
        }

        void DrawStartupAlertCard(Graphics g)
        {
            var cardF = new RectangleF(startupAlertRect.X + 0.5f, startupAlertRect.Y + 0.5f, startupAlertRect.Width - 1f, startupAlertRect.Height - 1f);
            GuardVisuals.DrawCardShell(g, cardF, GuardVisuals.DangerSoft, GuardVisuals.DangerInk, 1.2f, Theme.S(12));

            int iconSize = Theme.S(30);
            var iconBox = new RectangleF(Theme.S(16), startupAlertRect.Y + (startupAlertRect.Height - iconSize) / 2f, iconSize, iconSize);
            using (GraphicsPath round = Theme.Round(iconBox, Theme.S(8)))
            {
                using (var b = new SolidBrush(Theme.Mix(Theme.Surface, GuardVisuals.DangerInk, Theme.Dark ? 0.25f : 0.14f)))
                    g.FillPath(b, round);
            }
            GuardVisuals.DrawActionGlyph(g, new RectangleF(iconBox.X + Theme.S(7), iconBox.Y + Theme.S(7), Theme.S(16), Theme.S(16)), 0, GuardVisuals.DangerInk);

            int titleH = layerTitleFont.Height + Theme.S(2);
            TextRenderer.DrawText(g, "检测到 Claude / Cowork 开机自启动风险", layerTitleFont,
                new Rectangle(startupAlertTextBounds.X, startupAlertTextBounds.Y, startupAlertTextBounds.Width, titleH),
                GuardVisuals.DangerInk, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

            string fixDesc = (string.IsNullOrWhiteSpace(state.StartupGuardSummary)
                ? "检测到 CoworkVMService 或 Claude 自启动未被完全禁止。"
                : state.StartupGuardSummary) + " 点击右侧按钮可通过管理员权限彻底禁用，防止开机自动拉起暴露位置。";
            TextRenderer.DrawText(g, fixDesc, smallFont,
                new Rectangle(startupAlertTextBounds.X, startupAlertTextBounds.Y + titleH + Theme.S(3), startupAlertTextBounds.Width, Math.Max(0, startupAlertTextBounds.Height - titleH - Theme.S(3))),
                Theme.Ink, TextFormatFlags.NoPadding | TextFormatFlags.WordBreak);
        }

        void DrawDefenseLayersCard(Graphics g)
        {
            var cardF = new RectangleF(layersRect.X + 0.5f, layersRect.Y + 0.5f, layersRect.Width - 1f, layersRect.Height - 1f);
            GuardVisuals.DrawCardShell(g, cardF, Theme.Surface, Theme.Line, 1f, Theme.S(12));

            int pad = Theme.S(16);
            int innerW = Math.Max(Theme.S(120), layersRect.Width - pad * 2);
            TextRenderer.DrawText(g, "三层防泄漏防线", cardTitleFont,
                new Rectangle(pad, layersRect.Y + Theme.S(12), innerW / 2, Theme.S(22)), Theme.Ink,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);

            bool coreReady = state.ClashReachable && !state.PortMismatch && !state.StartupGuardRisk && config.HasBaseline();
            string sumText = state.Locked
                ? (state.HostsBlackholeActive ? "Clash + hosts 阻断中" : "已熔断阻断")
                : (coreReady ? "防护防线已就绪" : (!config.HasBaseline() ? "待绑定节点" : "部分防线需关注"));
            Color sumColor = state.Locked ? GuardVisuals.DangerInk : (coreReady ? GuardVisuals.OkInk : GuardVisuals.WarnInk);
            TextRenderer.DrawText(g, sumText, smallFont,
                new Rectangle(pad + innerW / 2, layersRect.Y + Theme.S(12), innerW - innerW / 2, Theme.S(22)), sumColor,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.Right);

            for (int i = 0; i < 3; i++)
            {
                DefenseLayerInfo info = layers[i];
                if (info == null) continue;
                Rectangle r = layerRects[i];
                bool isHover = hoverLayer == i;
                Color subBg = info.HighlightAlert
                    ? GuardVisuals.DangerSoft
                    : Theme.Mix(Theme.Bg, Theme.Surface, isHover ? 0.25f : 0.55f);
                Color subBorder = info.HighlightAlert
                    ? Theme.Mix(Theme.Line, GuardVisuals.DangerInk, 0.55f)
                    : Theme.Mix(Theme.Line, info.Ink, isHover ? 0.45f : 0.14f);

                using (GraphicsPath box = Theme.Round(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f), Theme.S(9)))
                {
                    using (var b = new SolidBrush(subBg)) g.FillPath(b, box);
                    using (var p = new Pen(subBorder)) g.DrawPath(p, box);
                }

                int ip = Theme.S(11);
                int glyphSize = Theme.S(20);
                GuardVisuals.DrawLayerGlyph(g, new RectangleF(r.X + ip, r.Y + Theme.S(11), glyphSize, glyphSize), i, info.Ink);

                int chipW = Math.Min(r.Width - ip * 2 - glyphSize - Theme.S(6), GuardVisuals.MeasureChipWidth(g, info.Badge, smallFont, false));
                if (chipW >= Theme.S(46))
                {
                    GuardVisuals.DrawStatusChip(g, r.Right - ip - chipW, r.Y + Theme.S(11), Theme.S(20),
                        info.Badge, smallFont, info.Ink, info.BadgeFill, false, 0f);
                }

                int titleY = r.Y + Theme.S(38);
                TextRenderer.DrawText(g, info.Title, layerTitleFont,
                    new Rectangle(r.X + ip, titleY, Math.Max(0, r.Width - ip * 2), layerTitleFont.Height + Theme.S(2)),
                    Theme.Ink, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

                int detY = titleY + layerTitleFont.Height + Theme.S(4);
                TextRenderer.DrawText(g, info.Detail, smallFont,
                    new Rectangle(r.X + ip, detY, Math.Max(0, r.Width - ip * 2), Math.Max(0, r.Bottom - detY - Theme.S(6))),
                    Theme.Muted, TextFormatFlags.NoPadding | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
            }
        }

        void DrawTelemetryCard(Graphics g)
        {
            var cardF = new RectangleF(metricsRect.X + 0.5f, metricsRect.Y + 0.5f, metricsRect.Width - 1f, metricsRect.Height - 1f);
            GuardVisuals.DrawCardShell(g, cardF, Theme.Surface, Theme.Line, 1f, Theme.S(12));

            int pad = Theme.S(16);
            int innerW = Math.Max(Theme.S(140), metricsRect.Width - pad * 2);
            TextRenderer.DrawText(g, "实时规则与防泄漏巡检", cardTitleFont,
                new Rectangle(pad, metricsRect.Y + Theme.S(12), innerW * 2 / 3, Theme.S(24)), Theme.Ink,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, auditTimeText, smallFont,
                new Rectangle(pad + innerW * 2 / 3, metricsRect.Y + Theme.S(12), innerW - innerW * 2 / 3, Theme.S(24)), Theme.Muted,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.Right);

            int keyColW = Math.Min(Theme.S(190), (int)(innerW * 0.34f));
            for (int i = 0; i < telemetryRows.Length; i++)
            {
                TelemetryRowInfo row = telemetryRows[i];
                if (row == null) continue;
                Rectangle r = metricRowRects[i];
                if (hoverMetric == i)
                {
                    using (GraphicsPath hl = Theme.Round(new RectangleF(r.X - Theme.S(6), r.Y + 1f, r.Width + Theme.S(12), r.Height - 2f), Theme.S(5)))
                    using (var hb = new SolidBrush(Theme.Mix(Theme.Surface, Theme.Ink, Theme.Dark ? 0.06f : 0.035f)))
                        g.FillPath(hb, hl);
                }

                using (var lp = new Pen(Theme.Line))
                    g.DrawLine(lp, r.X, r.Y, r.Right, r.Y);

                float dotD = Math.Max(4f, Theme.S(5));
                using (var db = new SolidBrush(row.DotInk))
                    g.FillEllipse(db, r.X + Theme.S(2), r.Y + (r.Height - dotD) / 2f, dotD, dotD);

                TextRenderer.DrawText(g, row.Key, smallFont,
                    new Rectangle(r.X + Theme.S(14), r.Y, Math.Max(0, keyColW - Theme.S(18)), r.Height),
                    Theme.Muted, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

                int tagW = string.IsNullOrEmpty(row.Tag) ? 0 : GuardVisuals.MeasureChipWidth(g, row.Tag, smallFont, false);
                if (r.Width - keyColW < tagW + Theme.S(100)) tagW = 0;
                if (tagW > 0)
                {
                    Color tagBg = Theme.Mix(Theme.Surface, row.DotInk, Theme.Dark ? 0.16f : 0.09f);
                    GuardVisuals.DrawStatusChip(g, r.Right - tagW, r.Y + (r.Height - Theme.S(20)) / 2, Theme.S(20),
                        row.Tag, smallFont, row.DotInk, tagBg, false, 0f);
                }

                int valX = r.X + keyColW;
                int valW = Math.Max(0, r.Right - valX - (tagW > 0 ? tagW + Theme.S(10) : 0));
                TextRenderer.DrawText(g, row.Value, bodyFont,
                    new Rectangle(valX, r.Y, valW, r.Height),
                    row.ValueInk, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
        }

        void DrawTimelineCard(Graphics g, Rectangle clip)
        {
            var cardF = new RectangleF(timelineRect.X + 0.5f, timelineRect.Y + 0.5f, timelineRect.Width - 1f, timelineRect.Height - 1f);
            GuardVisuals.DrawCardShell(g, cardF, Theme.Surface, Theme.Line, 1f, Theme.S(12));

            int pad = Theme.S(16);
            int headerRight = ShowToggleEventsButton ? ToggleEventsBtn.Left - Theme.S(10) : timelineRect.Right - pad;
            TextRenderer.DrawText(g, "检查站巡检与熔断记录", cardTitleFont,
                new Rectangle(pad, timelineRect.Y + Theme.S(12), Theme.S(200), Theme.S(24)), Theme.Ink,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, eventsSummaryText, smallFont,
                new Rectangle(pad + Theme.S(200), timelineRect.Y + Theme.S(12), Math.Max(0, headerRight - (pad + Theme.S(200))), Theme.S(24)),
                Theme.Muted, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.Right);

            int axisX = pad + Theme.S(60);
            int badgeX = axisX + Theme.S(13);
            int badgeW = Theme.S(40);

            for (int i = 0; i < timelineEvents.Count; i++)
            {
                TimelineEventInfo item = timelineEvents[i];
                Rectangle rr = item.RowBounds;
                if (!clip.IntersectsWith(rr)) continue;

                // Subtle highlight for the newest event or active lock entry.
                if (i == 0 && (item.IsLock || state.Events != null && state.Events.Count > 0))
                {
                    Color rowBg = Theme.Mix(Theme.Surface, item.IsLock ? item.Ink : Theme.Hover, item.IsLock ? (Theme.Dark ? 0.14f : 0.07f) : 0.45f);
                    using (GraphicsPath rowPill = Theme.Round(new RectangleF(rr.X - Theme.S(4), rr.Y + 1f, rr.Width + Theme.S(8), rr.Height - 2f), Theme.S(7)))
                    using (var rb = new SolidBrush(rowBg))
                        g.FillPath(rb, rowPill);
                }
                else if (i > 0)
                {
                    using (var sep = new Pen(Theme.Mix(Theme.Line, Theme.Surface, 0.35f)))
                        g.DrawLine(sep, badgeX, rr.Y, rr.Right, rr.Y);
                }

                float nodeY = rr.Y + Theme.S(15);
                if (timelineEvents.Count > 1)
                {
                    float topLine = i == 0 ? nodeY : rr.Y;
                    float botLine = i == timelineEvents.Count - 1 ? nodeY : rr.Bottom;
                    using (var axisPen = new Pen(Theme.Line, 1.2f))
                        g.DrawLine(axisPen, axisX, topLine, axisX, botLine);
                }

                float dotR = item.IsLock ? Theme.S(4) : Theme.S(3);
                if (item.IsLock)
                {
                    using (var ring = new SolidBrush(Color.FromArgb(48, item.Ink)))
                        g.FillEllipse(ring, axisX - Theme.S(7), nodeY - Theme.S(7), Theme.S(14), Theme.S(14));
                }
                using (var nb = new SolidBrush(item.Ink))
                    g.FillEllipse(nb, axisX - dotR, nodeY - dotR, dotR * 2f, dotR * 2f);

                TextRenderer.DrawText(g, item.Time, smallFont,
                    new Rectangle(pad, rr.Y + Theme.S(6), Theme.S(52), Theme.S(18)),
                    Theme.Muted, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);

                GuardVisuals.DrawStatusChip(g, badgeX, rr.Y + Theme.S(6), Theme.S(19),
                    item.Tag, smallFont, item.Ink, item.TagFill, false, 0f);

                TextRenderer.DrawText(g, item.Message, bodyFont, item.TextBounds,
                    i == 0 ? Theme.Ink : Theme.Muted,
                    TextFormatFlags.NoPadding | TextFormatFlags.WordBreak);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (heroTitleFont != null) heroTitleFont.Dispose();
                if (cardTitleFont != null) cardTitleFont.Dispose();
                if (bodyFont != null) bodyFont.Dispose();
                if (smallFont != null) smallFont.Dispose();
                if (chipFont != null) chipFont.Dispose();
                if (layerTitleFont != null) layerTitleFont.Dispose();
                tip.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    sealed class NetworkGuardView : UserControl
    {
        readonly GuardScrollHost scrollBody = new GuardScrollHost();
        readonly NetworkGuardCanvas canvas = new NetworkGuardCanvas();
        readonly NetworkGuardAnimator animator = new NetworkGuardAnimator();
        readonly Timer animTimer = new Timer { Interval = 40 };

        NetworkGuardConfig currentConfig = new NetworkGuardConfig();
        NetworkGuardState currentState = new NetworkGuardState();
        bool suppressToggle;
        bool busy;
        bool hostDriven;
        Form boundForm;

        public event EventHandler CheckNowRequested;
        public event EventHandler ManualLockRequested;
        public event EventHandler UnlockRequested;
        public event EventHandler RestoreAndUnlockRequested;
        public event EventHandler CalibrateRequested;
        public event EventHandler ConfigureRequested;
        public event EventHandler FixStartupRequested;
        public event Action<bool> AutoGuardToggled;
        public event Action<bool> AutoUnlockToggled;

        internal GuardScrollHost ScrollContainer { get { return scrollBody; } }
        internal NetworkGuardCanvas Canvas { get { return canvas; } }
        internal NetworkGuardAnimator Animator { get { return animator; } }
        internal bool IsStandaloneTimerRunning { get { return animTimer.Enabled; } }

        public NetworkGuardView()
        {
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            ForeColor = Theme.Ink;
            Font = new Font(Theme.SansFamily, 9f);
            AccessibleName = "Claude 检查站与异常锁死";

            scrollBody.AutoScroll = true;
            scrollBody.BackColor = Theme.Bg;

            canvas.UnlockBtn.Click += (s, a) => { var h = UnlockRequested; if (h != null) h(this, EventArgs.Empty); };
            canvas.RestoreUnlockBtn.Click += (s, a) => { var h = RestoreAndUnlockRequested; if (h != null) h(this, EventArgs.Empty); };
            canvas.ManualLockBtn.Click += (s, a) => { var h = ManualLockRequested; if (h != null) h(this, EventArgs.Empty); };
            canvas.CheckNowBtn.Click += (s, a) => { var h = CheckNowRequested; if (h != null) h(this, EventArgs.Empty); };
            canvas.CalibrateBtn.Click += (s, a) => { var h = CalibrateRequested; if (h != null) h(this, EventArgs.Empty); };
            canvas.ConfigureBtn.Click += (s, a) => { var h = ConfigureRequested; if (h != null) h(this, EventArgs.Empty); };
            canvas.SetupBtn.Click += (s, a) => { var h = ConfigureRequested; if (h != null) h(this, EventArgs.Empty); };
            canvas.FixStartupBtn.Click += (s, a) => { var h = FixStartupRequested; if (h != null) h(this, EventArgs.Empty); };
            canvas.AutoGuardToggle.CheckedChanged += (s, a) =>
            {
                if (suppressToggle) return;
                var h = AutoGuardToggled;
                if (h != null) h(canvas.AutoGuardToggle.Checked);
            };
            canvas.AutoUnlockToggle.CheckedChanged += (s, a) =>
            {
                if (suppressToggle) return;
                var h = AutoUnlockToggled;
                if (h != null) h(canvas.AutoUnlockToggle.Checked);
            };

            canvas.LayoutHeightChanged += (s, a) => ArrangeCanvas();

            scrollBody.Controls.Add(canvas);
            Controls.Add(scrollBody);

            Resize += (s, a) => Arrange();
            scrollBody.ClientSizeChanged += (s, a) => ArrangeCanvas();
            VisibleChanged += (s, a) => SyncStandaloneTimer();
            ParentChanged += (s, a) => RebindParentForm();

            animTimer.Tick += (s, a) =>
            {
                if (hostDriven || !CanAnimateNow()) { animTimer.Stop(); return; }
                StepAnimation(0.04f);
            };

            ApplyState(currentConfig, currentState, false);
        }

        public void SetBusy(bool value)
        {
            busy = value;
            canvas.SetBusy(value);
        }

        public void ApplyState(NetworkGuardConfig config, NetworkGuardState state, bool isBusy)
        {
            currentConfig = config ?? new NetworkGuardConfig();
            currentState = state ?? new NetworkGuardState();
            busy = isBusy;

            suppressToggle = true;
            canvas.AutoGuardToggle.Checked = currentConfig.Enabled;
            canvas.AutoUnlockToggle.Checked = currentConfig.AutoUnlockEnabled;
            suppressToggle = false;

            bool warning = !currentState.Locked && currentConfig.Enabled && !string.IsNullOrWhiteSpace(currentState.PendingWarning);
            animator.SyncState(currentState.Locked, warning, currentConfig.Enabled);
            canvas.ApplyData(currentConfig, currentState, busy, animator);
            ArrangeCanvas();
            SyncStandaloneTimer();
        }

        internal void SetHostDriven(bool value)
        {
            hostDriven = value;
            if (hostDriven) animTimer.Stop();
            else SyncStandaloneTimer();
        }

        internal void AdvanceHostFrame()
        {
            if (!CanAnimateNow()) return;
            StepAnimation(0.04f);
        }

        internal bool StepAnimation(float dtSeconds)
        {
            bool wasTransitioning = animator.IsTransitioning;
            bool dirty = animator.Step(dtSeconds);
            if (!dirty) return false;

            if (wasTransitioning || animator.IsTransitioning)
            {
                canvas.SyncButtonSurfaces();
                canvas.Invalidate();
            }
            else
                canvas.Invalidate(canvas.HeroCardRect);
            return true;
        }

        internal void RefreshTheme()
        {
            BackColor = Theme.Bg;
            ForeColor = Theme.Ink;
            scrollBody.BackColor = Theme.Bg;
            canvas.RefreshTheme();
            ArrangeCanvas();
        }

        bool CanAnimateNow()
        {
            if (IsDisposed || !Visible || !IsHandleCreated) return false;
            Form form = FindForm();
            return form != null && form.Visible && form.WindowState != FormWindowState.Minimized;
        }

        void SyncStandaloneTimer()
        {
            if (hostDriven) { animTimer.Stop(); return; }
            if (CanAnimateNow())
            {
                if (!animTimer.Enabled) animTimer.Start();
            }
            else
            {
                animTimer.Stop();
            }
        }

        void RebindParentForm()
        {
            if (boundForm != null)
            {
                boundForm.VisibleChanged -= OnHostFormChanged;
                boundForm.Resize -= OnHostFormChanged;
            }
            boundForm = FindForm();
            if (boundForm != null)
            {
                boundForm.VisibleChanged += OnHostFormChanged;
                boundForm.Resize += OnHostFormChanged;
            }
            SyncStandaloneTimer();
        }

        void OnHostFormChanged(object sender, EventArgs e)
        {
            SyncStandaloneTimer();
        }

        void Arrange()
        {
            scrollBody.SetBounds(0, 0, Width, Height);
            ArrangeCanvas();
        }

        void ArrangeCanvas()
        {
            // Reserve scrollbar gutter consistently so resizing never oscillates at thresholds.
            int width = Math.Max(Theme.S(360), scrollBody.Width - SystemInformation.VerticalScrollBarWidth - Theme.S(4));
            int savedX = -scrollBody.AutoScrollPosition.X;
            int savedY = -scrollBody.AutoScrollPosition.Y;

            if (canvas.Width != width)
            {
                canvas.Width = width;
                canvas.RecalculateLayout(false);
            }

            int neededHeight = Math.Max(Theme.S(200), canvas.DesiredHeight);
            if (canvas.Height != neededHeight)
                canvas.Height = neededHeight;

            var targetMin = new Size(0, neededHeight);
            if (scrollBody.AutoScrollMinSize != targetMin)
            {
                scrollBody.AutoScrollMinSize = targetMin;
                int maxScroll = Math.Max(0, neededHeight - scrollBody.ClientSize.Height);
                int clampedY = Math.Max(0, Math.Min(savedY, maxScroll));
                if (-scrollBody.AutoScrollPosition.Y != clampedY || -scrollBody.AutoScrollPosition.X != savedX)
                    scrollBody.AutoScrollPosition = new Point(savedX, clampedY);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (boundForm != null)
                {
                    boundForm.VisibleChanged -= OnHostFormChanged;
                    boundForm.Resize -= OnHostFormChanged;
                    boundForm = null;
                }
                animTimer.Stop();
                animTimer.Dispose();
                Font.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    sealed class NetworkGuardAlertDialog : Form
    {
        readonly Pill openShieldBtn = new Pill("打开检查站", PillKind.Primary);
        readonly Pill unlockBtn = new Pill("核验并解锁", PillKind.Ghost);
        readonly Pill closeBtn = new Pill("保持锁死", PillKind.Quiet);
        readonly NetworkGuardAnimator animator = new NetworkGuardAnimator();
        readonly Timer animTimer = new Timer { Interval = 40 };

        Font titleFont;
        Font bodyFont;
        Font smallFont;
        Font chipFont;

        string lockReason = "检测到网络或规则异常，已紧急暂停锁死 Claude / Anthropic 访问。";
        string lockCode = "LOCKDOWN";
        string lockedAtText = string.Empty;
        string lastLockTimeKey;

        Rectangle shieldSlotRect;
        Rectangle titleBounds;
        Rectangle metaBounds;
        Rectangle reasonCardRect;
        Rectangle reasonTextBounds;
        Rectangle actionsCardRect;
        readonly Rectangle[] actionLineRects = new Rectangle[3];
        const string DefaultRecoveryActionLine = "确认已切回固定节点且代理稳定后会自动解锁，也可随时点击「核验并解锁」立即核验";
        string[] actionLines = new[]
        {
            "Clash 已尝试切至 REJECT 并实时切断现存 Claude / Anthropic 连接",
            "锁死期间将持续拦截新的未授权 Claude / Anthropic 出站连接",
            DefaultRecoveryActionLine
        };

        public event EventHandler OpenShieldClicked;
        public event EventHandler UnlockClicked;

        internal NetworkGuardAnimator Animator { get { return animator; } }
        internal bool IsAnimationRunning { get { return animTimer.Enabled; } }
        internal Rectangle ReasonCardBounds { get { return reasonCardRect; } }
        internal Rectangle ActionsCardBounds { get { return actionsCardRect; } }
        internal string RecoveryActionText { get { return actionLines[2]; } }
        internal int LayoutPassCount { get; private set; }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.TintCaption(Handle);
        }

        public NetworkGuardAlertDialog()
        {
            Text = "Claude 检查站 · 紧急暂停锁死";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            TopMost = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            InitFonts();
            BackColor = Theme.Bg;
            ForeColor = Theme.Ink;
            Font = new Font(Theme.SansFamily, 9.5f);

            openShieldBtn.Click += (s, a) => { var h = OpenShieldClicked; if (h != null) h(this, EventArgs.Empty); Close(); };
            unlockBtn.Click += (s, a) => { var h = UnlockClicked; if (h != null) h(this, EventArgs.Empty); };
            closeBtn.Click += (s, a) => Close();

            Controls.AddRange(new Control[] { openShieldBtn, unlockBtn, closeBtn });
            AcceptButton = openShieldBtn;
            CancelButton = closeBtn;

            animator.TriggerLockEntrance();
            animTimer.Tick += (s, a) =>
            {
                if (!Visible || WindowState == FormWindowState.Minimized) { animTimer.Stop(); return; }
                animator.Step(0.04f);
                Invalidate();
            };

            VisibleChanged += (s, a) => SyncTimer();
            Resize += (s, a) => SyncTimer();
            FormClosed += (s, a) => animTimer.Stop();

            LayoutAlert();
        }

        void InitFonts()
        {
            titleFont = new Font(Theme.SerifFamily, 14f, FontStyle.Bold);
            bodyFont = new Font(Theme.SansFamily, 9.2f);
            smallFont = new Font(Theme.SansFamily, 8.5f);
            chipFont = new Font(Theme.SansFamily, 8.2f, FontStyle.Bold);
        }

        public void RefreshTheme()
        {
            BackColor = Theme.Bg;
            ForeColor = Theme.Ink;
            openShieldBtn.BackColor = Theme.Bg;
            unlockBtn.BackColor = Theme.Bg;
            closeBtn.BackColor = Theme.Bg;
            LayoutAlert();
            Invalidate(true);
        }

        public void UpdateAlert(NetworkGuardState state, NetworkGuardConfig config = null)
        {
            if (state == null) return;
            string nextReason = string.IsNullOrWhiteSpace(state.LockReason)
                ? "检测到网络或规则异常，已触发安全暂停锁死。"
                : state.LockReason;
            string nextCode = string.IsNullOrWhiteSpace(state.LockReasonCode) ? "LOCKDOWN" : state.LockReasonCode;
            string nextLockedAt = GuardVisuals.FormatLocalTime(state.LockedAtUtc);

            string targetGroup = config != null && !string.IsNullOrWhiteSpace(config.GateGroupName)
                ? ("「" + config.GateGroupName + "」")
                : (config != null && !string.IsNullOrWhiteSpace(config.ManualGroupName)
                    ? ("「" + config.ManualGroupName + "」")
                    : "目标代理组");
            string line0 = "Clash " + targetGroup + " 已切换为 REJECT（若支持）并切断现存 Claude / Anthropic 连接";
            string line1 = state.HostsBlackholeActive
                ? "系统 hosts 应急黑洞已启用并刷新 DNS，阻断浏览器与本机直连"
                : "检查站持续巡检，锁死期间自动切断任何新增 Claude / Anthropic 连接";
            string line2 = string.IsNullOrWhiteSpace(state.AutoUnlockStatus)
                ? DefaultRecoveryActionLine
                : state.AutoUnlockStatus;
            string key = (state.LockedAtUtc ?? "") + "|" + nextCode;

            bool contentChanged = !string.Equals(lockReason, nextReason, StringComparison.Ordinal) ||
                !string.Equals(lockCode, nextCode, StringComparison.Ordinal) ||
                !string.Equals(lockedAtText, nextLockedAt, StringComparison.Ordinal) ||
                !string.Equals(actionLines[0], line0, StringComparison.Ordinal) ||
                !string.Equals(actionLines[1], line1, StringComparison.Ordinal) ||
                !string.Equals(actionLines[2], line2, StringComparison.Ordinal);
            bool newLock = !string.Equals(lastLockTimeKey, key, StringComparison.Ordinal);

            if (!contentChanged && !newLock)
            {
                SyncTimer();
                return;
            }

            lockReason = nextReason;
            lockCode = nextCode;
            lockedAtText = nextLockedAt;
            actionLines[0] = line0;
            actionLines[1] = line1;
            actionLines[2] = line2;

            if (newLock)
            {
                lastLockTimeKey = key;
                animator.TriggerLockEntrance();
            }
            LayoutAlert();
            SyncTimer();
            Invalidate();
        }

        internal void SetPreviewPose(float lockProgress, float impactRipple, float pulseTime)
        {
            animator.SetPreviewPose(lockProgress, impactRipple, 0f, pulseTime);
            Invalidate();
        }

        void SyncTimer()
        {
            if (!IsDisposed && IsHandleCreated && Visible && WindowState != FormWindowState.Minimized)
            {
                if (!animTimer.Enabled) animTimer.Start();
            }
            else
            {
                animTimer.Stop();
            }
        }

        public void LayoutAlert()
        {
            LayoutPassCount++;
            int width = Theme.S(532);
            int pad = Theme.S(22);
            int innerW = width - pad * 2;
            int shieldSize = Theme.S(58);
            int headerLeft = pad + shieldSize + Theme.S(16);
            int headerW = Math.Max(Theme.S(200), width - headerLeft - pad);

            using (var bmp = new Bitmap(1, 1))
            using (var g = Graphics.FromImage(bmp))
            {
                int headerTop = Theme.S(20);
                shieldSlotRect = new Rectangle(pad, headerTop, shieldSize, shieldSize);
                int titleH = Math.Max(Theme.S(28), titleFont.Height + Theme.S(2));
                titleBounds = new Rectangle(headerLeft, headerTop + Theme.S(2), headerW, titleH);
                metaBounds = new Rectangle(headerLeft, titleBounds.Bottom + Theme.S(6), headerW, Theme.S(22));

                int headerBottom = Math.Max(shieldSlotRect.Bottom, metaBounds.Bottom);
                int ry = headerBottom + Theme.S(16);
                int rPad = Theme.S(14);
                int reasonLabelH = smallFont.Height + Theme.S(2);
                int reasonTextW = innerW - rPad * 2 - Theme.S(4);
                string reasonDisplay = lockReason;
                int reasonTextH = Math.Max(bodyFont.Height + Theme.S(4),
                    TextRenderer.MeasureText(g, reasonDisplay, bodyFont, new Size(reasonTextW, 0),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height + Theme.S(4));
                int reasonH = rPad + reasonLabelH + Theme.S(5) + reasonTextH + rPad;

                reasonCardRect = new Rectangle(pad, ry, innerW, reasonH);
                reasonTextBounds = new Rectangle(pad + rPad + Theme.S(4), ry + rPad + reasonLabelH + Theme.S(5), reasonTextW, reasonTextH);

                int ay = reasonCardRect.Bottom + Theme.S(12);
                int ap = Theme.S(14);
                int gly = Theme.S(14);
                int lineLeft = pad + ap + gly + Theme.S(8);
                int lineW = Math.Max(Theme.S(140), innerW - ap * 2 - gly - Theme.S(8));
                int minLineH = Math.Max(Theme.S(24), smallFont.Height + Theme.S(7));
                int twoLineMeasured = TextRenderer.MeasureText(g, "自动解锁核验状态\r\n自动解锁核验状态", smallFont, new Size(lineW, 0),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height + Theme.S(6);
                int stableRecoveryMinH = Math.Max(minLineH, twoLineMeasured);
                int lineY = ay + Theme.S(33);
                for (int i = 0; i < actionLines.Length; i++)
                {
                    int measured = TextRenderer.MeasureText(g, actionLines[i], smallFont, new Size(lineW, 0),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height + Theme.S(6);
                    int lh = Math.Max(i == 2 ? stableRecoveryMinH : minLineH, measured);
                    actionLineRects[i] = new Rectangle(lineLeft, lineY, lineW, lh);
                    lineY += lh;
                }
                int actionsH = (lineY - ay) + Theme.S(10);
                actionsCardRect = new Rectangle(pad, ay, innerW, actionsH);

                int btnY = actionsCardRect.Bottom + Theme.S(18);
                int btnH = Theme.S(34);
                SetBoundsIfChanged(openShieldBtn, width - pad - Theme.S(122), btnY, Theme.S(122), btnH);
                SetBoundsIfChanged(unlockBtn, openShieldBtn.Left - Theme.S(8) - Theme.S(104), btnY, Theme.S(104), btnH);
                SetBoundsIfChanged(closeBtn, pad, btnY, Theme.S(92), btnH);

                var targetSize = new Size(width, btnY + btnH + pad);
                if (ClientSize != targetSize) ClientSize = targetSize;
            }
        }

        static void SetBoundsIfChanged(Control c, int x, int y, int w, int h)
        {
            if (c.Left != x || c.Top != y || c.Width != w || c.Height != h)
                c.SetBounds(x, y, w, h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.Clear(Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            // Top animated emergency strip.
            GuardVisuals.DrawShimmerStrip(g, new RectangleF(0, 0, ClientSize.Width, Theme.S(14)), 0f, GuardVisuals.DangerInk, animator.PulseTime, true);

            // Animated padlock shield.
            GuardVisuals.DrawAnimatedShield(g,
                new RectangleF(shieldSlotRect.X, shieldSlotRect.Y, shieldSlotRect.Width, shieldSlotRect.Height),
                animator, true, false, true);

            // Serif alert headline.
            TextRenderer.DrawText(g, "已紧急暂停锁死 Claude 访问", titleFont, titleBounds, GuardVisuals.DangerInk,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter);

            // Reason code & lock time chips.
            int chipW = GuardVisuals.DrawStatusChip(g, metaBounds.X, metaBounds.Y, Theme.S(20),
                lockCode, chipFont, GuardVisuals.DangerInk, GuardVisuals.DangerSoft, true,
                0.5f + 0.5f * (float)Math.Sin(animator.PulseTime * 3.5f));
            if (!string.IsNullOrEmpty(lockedAtText))
            {
                GuardVisuals.DrawStatusChip(g, metaBounds.X + chipW + Theme.S(8), metaBounds.Y, Theme.S(20),
                    "锁死于 " + lockedAtText, smallFont, Theme.Muted,
                    Theme.Mix(Theme.Surface, Theme.Muted, Theme.Dark ? 0.14f : 0.08f), false, 0f);
            }

            // Reason card with accent left rail.
            var rRectF = new RectangleF(reasonCardRect.X + 0.5f, reasonCardRect.Y + 0.5f, reasonCardRect.Width - 1f, reasonCardRect.Height - 1f);
            GuardVisuals.DrawCardShell(g, rRectF, GuardVisuals.DangerSoft,
                Theme.Mix(Theme.Line, GuardVisuals.DangerInk, 0.45f), 1f, Theme.S(10));
            GraphicsState save = g.Save();
            using (GraphicsPath rClip = Theme.Round(rRectF, Theme.S(10)))
            {
                g.SetClip(rClip);
                using (var bar = new SolidBrush(GuardVisuals.DangerInk))
                    g.FillRectangle(bar, rRectF.X, rRectF.Y, Math.Max(3f, Theme.S(4)), rRectF.Height);
            }
            g.Restore(save);

            TextRenderer.DrawText(g, "触发熔断原因", smallFont,
                new Rectangle(reasonTextBounds.X, reasonCardRect.Y + Theme.S(12), reasonTextBounds.Width, smallFont.Height + Theme.S(2)),
                GuardVisuals.DangerInk, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(g, lockReason, bodyFont, reasonTextBounds, Theme.Ink,
                TextFormatFlags.NoPadding | TextFormatFlags.WordBreak);

            // Executed protection steps card.
            var aRectF = new RectangleF(actionsCardRect.X + 0.5f, actionsCardRect.Y + 0.5f, actionsCardRect.Width - 1f, actionsCardRect.Height - 1f);
            GuardVisuals.DrawCardShell(g, aRectF, Theme.Surface, Theme.Line, 1f, Theme.S(10));
            int ap = Theme.S(14);
            TextRenderer.DrawText(g, "已自动执行的保护措施", smallFont,
                new Rectangle(actionsCardRect.X + ap, actionsCardRect.Y + Theme.S(10), actionsCardRect.Width - ap * 2, Theme.S(18)),
                Theme.Ink, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);

            int gly = Theme.S(14);
            for (int i = 0; i < actionLines.Length; i++)
            {
                Rectangle lr = actionLineRects[i];
                Color glyInk = i < 2 ? GuardVisuals.DangerInk : GuardVisuals.OkInk;
                int glyTop = lr.Y + Math.Max(0, (Math.Min(lr.Height, smallFont.Height + Theme.S(7)) - gly) / 2);
                GuardVisuals.DrawActionGlyph(g, new RectangleF(actionsCardRect.X + ap, glyTop, gly, gly), i, glyInk);
                TextRenderer.DrawText(g, actionLines[i], smallFont,
                    new Rectangle(lr.X, lr.Y + Theme.S(2), lr.Width, Math.Max(0, lr.Height - Theme.S(2))),
                    i == 2 ? Theme.Ink : Theme.Muted, TextFormatFlags.NoPadding | TextFormatFlags.WordBreak);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                animTimer.Stop();
                animTimer.Dispose();
                if (titleFont != null) titleFont.Dispose();
                if (bodyFont != null) bodyFont.Dispose();
                if (smallFont != null) smallFont.Dispose();
                if (chipFont != null) chipFont.Dispose();
                Font.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    sealed class NetworkGuardSettingsDialog : Form
    {
        const string NoGateOption = "（不使用 · 单组模式）";

        readonly NetworkGuardService service;
        readonly TextBox controllerBox = new TextBox();
        readonly TextBox secretBox = new TextBox { UseSystemPasswordChar = true };
        readonly TextBox portBox = new TextBox();
        readonly TextBox processBox = new TextBox();
        readonly ComboBox manualGroupBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
        readonly ComboBox gateGroupBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
        readonly ComboBox nodeBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
        readonly TextBox exitIpBox = new TextBox();
        readonly TextBox forbiddenBox = new TextBox();
        readonly CheckBox strictNodeCheck = new CheckBox { Text = "严格锁定节点（节点变更立即锁死）", AutoSize = true };
        readonly CheckBox strictIpCheck = new CheckBox { Text = "严格锁定出口 IP（出口 IP 漂移立即锁死）", AutoSize = true };
        readonly CheckBox requireRuleCheck = new CheckBox { Text = "强制要求 Clash 处于 rule（规则）模式", AutoSize = true };
        readonly CheckBox autoUnlockCheck = new CheckBox { Text = "确认切回固定节点且网络稳定后自动解锁（不主动改节点）", AutoSize = true };
        readonly CheckBox autoStartupCheck = new CheckBox { Text = "启用护盾时自动压制当前用户 Claude/Cowork 自启项", AutoSize = true };
        readonly CheckBox enableNowCheck = new CheckBox { Text = "保存后立即开启实时自动熔断", AutoSize = true };
        readonly Label statusLabel = new Label { AutoEllipsis = true };

        readonly Pill fetchBtn = new Pill("读取 Clash", PillKind.Ghost);
        readonly Pill probeBtn = new Pill("探测当前 IP", PillKind.Ghost);
        readonly Pill saveBtn = new Pill("保存配置", PillKind.Primary);
        readonly Pill cancelBtn = new Pill("取消", PillKind.Quiet);

        List<ClashProxyGroup> loadedGroups = new List<ClashProxyGroup>();
        int detectedMixedPort;
        bool busy;

        public NetworkGuardConfig ResultConfig { get; private set; }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.TintCaption(Handle);
        }

        public NetworkGuardSettingsDialog(NetworkGuardService service, NetworkGuardConfig current)
        {
            this.service = service;
            NetworkGuardConfig cfg = current ?? new NetworkGuardConfig();

            Text = "检查站 · 节点与规则设置";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Theme.Bg;
            ForeColor = Theme.Ink;
            Font = new Font(Theme.SansFamily, 9f);

            int w = Theme.S(580);
            int pad = Theme.S(20);
            int labelW = Theme.S(118);
            int inputX = pad + labelW + Theme.S(8);
            int inputW = w - inputX - pad;
            int y = Theme.S(16);
            int rowH = Theme.S(26);
            int gap = Theme.S(10);

            var intro = new Label
            {
                Text = "适配任意 Clash Verge Rev / Mihomo / Clash 节点：留空控制接口将自动连接本地管道或 9097/9090 端口。",
                ForeColor = Theme.Muted,
                Font = new Font(Theme.SansFamily, 8.5f),
                Bounds = new Rectangle(pad, y, w - pad * 2, Theme.S(34))
            };
            Controls.Add(intro);
            y = intro.Bottom + Theme.S(8);

            // Row 1: Controller URL + Fetch button
            int fetchW = Theme.S(98);
            AddLabel("控制接口（可选）", pad, y, labelW, rowH);
            StyleInput(controllerBox);
            controllerBox.Bounds = new Rectangle(inputX, y, inputW - fetchW - Theme.S(8), rowH);
            controllerBox.Text = cfg.ControllerUrl ?? string.Empty;
            fetchBtn.Bounds = new Rectangle(controllerBox.Right + Theme.S(8), y - Theme.S(1), fetchW, rowH + Theme.S(2));
            fetchBtn.SurfaceColor = Theme.Bg;
            fetchBtn.Click += (s, a) => LoadFromClash();
            Controls.AddRange(new Control[] { controllerBox, fetchBtn });
            y += rowH + gap;

            // Row 2: Secret
            AddLabel("API Secret（可选）", pad, y, labelW, rowH);
            StyleInput(secretBox);
            secretBox.Bounds = new Rectangle(inputX, y, inputW, rowH);
            secretBox.Text = cfg.MihomoSecret ?? string.Empty;
            Controls.Add(secretBox);
            y += rowH + gap;

            // Row 3: Port & Process
            AddLabel("代理端口 / 进程", pad, y, labelW, rowH);
            int portW = Theme.S(92);
            StyleInput(portBox);
            portBox.Bounds = new Rectangle(inputX, y, portW, rowH);
            portBox.Text = cfg.ExpectedPort > 0 ? cfg.ExpectedPort.ToString() : string.Empty;
            var procHint = new Label
            {
                Text = "进程名（留空自动）",
                ForeColor = Theme.Muted,
                TextAlign = ContentAlignment.MiddleRight,
                Bounds = new Rectangle(portBox.Right + Theme.S(6), y, Theme.S(116), rowH)
            };
            StyleInput(processBox);
            processBox.Bounds = new Rectangle(procHint.Right + Theme.S(6), y, Math.Max(Theme.S(80), inputX + inputW - (procHint.Right + Theme.S(6))), rowH);
            processBox.Text = cfg.ExpectedProcess ?? string.Empty;
            Controls.AddRange(new Control[] { portBox, procHint, processBox });
            y += rowH + gap;

            // Row 4: Manual selector group
            AddLabel("目标代理组", pad, y, labelW, rowH);
            StyleCombo(manualGroupBox);
            manualGroupBox.Bounds = new Rectangle(inputX, y, inputW, rowH);
            manualGroupBox.Text = cfg.ManualGroupName ?? string.Empty;
            manualGroupBox.SelectedIndexChanged += (s, a) => SyncNodesForSelectedGroup(true);
            Controls.Add(manualGroupBox);
            y += rowH + gap;

            // Row 5: Optional Gate group
            AddLabel("门控组（可选）", pad, y, labelW, rowH);
            StyleCombo(gateGroupBox);
            gateGroupBox.Bounds = new Rectangle(inputX, y, inputW, rowH);
            gateGroupBox.Items.Add(NoGateOption);
            gateGroupBox.Text = string.IsNullOrWhiteSpace(cfg.GateGroupName) ? NoGateOption : cfg.GateGroupName;
            Controls.Add(gateGroupBox);
            y += rowH + gap;

            // Row 6: Locked Node
            AddLabel("锁定节点", pad, y, labelW, rowH);
            StyleCombo(nodeBox);
            nodeBox.Bounds = new Rectangle(inputX, y, inputW, rowH);
            nodeBox.Text = cfg.LockedNodeName ?? string.Empty;
            Controls.Add(nodeBox);
            y += rowH + gap;

            // Row 7: Locked Exit IP + Probe button
            int probeW = Theme.S(98);
            AddLabel("锁定出口 IP", pad, y, labelW, rowH);
            StyleInput(exitIpBox);
            exitIpBox.Bounds = new Rectangle(inputX, y, inputW - probeW - Theme.S(8), rowH);
            exitIpBox.Text = cfg.LockedExitIp ?? string.Empty;
            probeBtn.Bounds = new Rectangle(exitIpBox.Right + Theme.S(8), y - Theme.S(1), probeW, rowH + Theme.S(2));
            probeBtn.SurfaceColor = Theme.Bg;
            probeBtn.Click += (s, a) => ProbeCurrentIp();
            Controls.AddRange(new Control[] { exitIpBox, probeBtn });
            y += rowH + gap;

            // Row 8: Forbidden nodes
            AddLabel("禁止项（逗号分隔）", pad, y, labelW, rowH);
            StyleInput(forbiddenBox);
            forbiddenBox.Bounds = new Rectangle(inputX, y, inputW, rowH);
            List<string> forb = cfg.ForbiddenNodes != null && cfg.ForbiddenNodes.Count > 0
                ? cfg.ForbiddenNodes
                : NetworkGuardConfig.DefaultForbiddenNodes();
            forbiddenBox.Text = string.Join(", ", forb.ToArray());
            Controls.Add(forbiddenBox);
            y += rowH + Theme.S(12);

            // Checkboxes
            strictNodeCheck.Checked = cfg.StrictNodeLock;
            strictIpCheck.Checked = cfg.StrictIpLock;
            requireRuleCheck.Checked = cfg.RequireRuleMode;
            autoUnlockCheck.Checked = cfg.AutoUnlockEnabled;
            autoStartupCheck.Checked = cfg.AutoEnforceStartupGuard;
            enableNowCheck.Checked = cfg.Enabled || !cfg.HasBaseline();

            CheckBox[] checks = { strictNodeCheck, strictIpCheck, requireRuleCheck, autoUnlockCheck, autoStartupCheck, enableNowCheck };
            for (int i = 0; i < checks.Length; i++)
            {
                checks[i].ForeColor = Theme.Ink;
                checks[i].BackColor = Theme.Bg;
                checks[i].Location = new Point(inputX, y);
                Controls.Add(checks[i]);
                y += Theme.S(24);
            }

            y += Theme.S(4);
            statusLabel.ForeColor = Theme.Muted;
            statusLabel.Font = new Font(Theme.SansFamily, 8.5f);
            statusLabel.Bounds = new Rectangle(pad, y, w - pad * 2, Theme.S(22));
            statusLabel.Text = "提示：点击「读取 Clash」可自动拉取你的全部代理组和当前节点。";
            Controls.Add(statusLabel);
            y = statusLabel.Bottom + Theme.S(12);

            int btnH = Theme.S(34);
            saveBtn.Bounds = new Rectangle(w - pad - Theme.S(106), y, Theme.S(106), btnH);
            cancelBtn.Bounds = new Rectangle(saveBtn.Left - Theme.S(10) - Theme.S(82), y, Theme.S(82), btnH);
            saveBtn.SurfaceColor = Theme.Bg;
            cancelBtn.SurfaceColor = Theme.Bg;
            saveBtn.Click += (s, a) => SaveAndClose();
            cancelBtn.Click += (s, a) => { DialogResult = DialogResult.Cancel; Close(); };
            Controls.AddRange(new Control[] { saveBtn, cancelBtn });
            AcceptButton = saveBtn;
            CancelButton = cancelBtn;

            ClientSize = new Size(w, saveBtn.Bottom + Theme.S(18));

            Shown += (s, a) => LoadFromClash();
        }

        void AddLabel(string text, int x, int y, int w, int h)
        {
            Controls.Add(new Label
            {
                Text = text,
                ForeColor = Theme.Muted,
                TextAlign = ContentAlignment.MiddleLeft,
                Bounds = new Rectangle(x, y, w, h)
            });
        }

        static void StyleInput(TextBox box)
        {
            box.BackColor = Theme.Surface;
            box.ForeColor = Theme.Ink;
            box.BorderStyle = BorderStyle.FixedSingle;
        }

        static void StyleCombo(ComboBox box)
        {
            box.BackColor = Theme.Surface;
            box.ForeColor = Theme.Ink;
            box.FlatStyle = FlatStyle.Flat;
        }

        void SetDialogBusy(bool value, string message)
        {
            busy = value;
            fetchBtn.Enabled = !value;
            probeBtn.Enabled = !value;
            saveBtn.Enabled = !value;
            if (message != null) statusLabel.Text = message;
        }

        NetworkGuardConfig BuildProbeConfig()
        {
            var cfg = service != null ? service.GetConfig() : new NetworkGuardConfig();
            cfg.ControllerUrl = controllerBox.Text.Trim();
            cfg.MihomoSecret = secretBox.Text.Trim();
            int p;
            cfg.ExpectedPort = int.TryParse(portBox.Text.Trim(), out p) && p > 0 && p <= 65535 ? p : 0;
            cfg.ExpectedProcess = processBox.Text.Trim();
            return cfg;
        }

        void LoadFromClash()
        {
            if (service == null || busy) return;
            NetworkGuardConfig probeCfg = BuildProbeConfig();
            if (!string.IsNullOrEmpty(probeCfg.ControllerUrl) && !MihomoApiClient.IsSafeLoopbackUrl(probeCfg.ControllerUrl))
            {
                statusLabel.ForeColor = GuardVisuals.DangerInk;
                statusLabel.Text = "控制接口仅允许本机回环 HTTP 地址（例如 http://127.0.0.1:9090）。";
                return;
            }

            statusLabel.ForeColor = Theme.Muted;
            SetDialogBusy(true, "正在连接 Clash / Mihomo 读取代理组与端口…");
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                ClashSnapshot snap = service.FetchClashSnapshot(probeCfg);
                PortOwnerSnapshot owner = snap.Reachable && snap.MixedPort > 0
                    ? service.InspectPortOwner(snap.MixedPort)
                    : null;
                if (IsDisposed) return;
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (IsDisposed) return;
                        if (!snap.Reachable)
                        {
                            statusLabel.ForeColor = GuardVisuals.WarnInk;
                            SetDialogBusy(false, snap.Error ?? "未检测到运行中的 Clash / Mihomo，你也可以手动填写配置。");
                            return;
                        }

                        loadedGroups = snap.SelectorGroups ?? new List<ClashProxyGroup>();
                        detectedMixedPort = snap.MixedPort;

                        if (string.IsNullOrWhiteSpace(portBox.Text) && snap.MixedPort > 0)
                            portBox.Text = snap.MixedPort.ToString();
                        if (string.IsNullOrWhiteSpace(processBox.Text) && owner != null && owner.Listening && !string.IsNullOrWhiteSpace(owner.ProcessName))
                            processBox.Text = owner.ProcessName;

                        string prevManual = manualGroupBox.Text.Trim();
                        string prevGate = gateGroupBox.Text.Trim();

                        manualGroupBox.BeginUpdate();
                        gateGroupBox.BeginUpdate();
                        try
                        {
                            manualGroupBox.Items.Clear();
                            gateGroupBox.Items.Clear();
                            gateGroupBox.Items.Add(NoGateOption);
                            for (int i = 0; i < loadedGroups.Count; i++)
                            {
                                manualGroupBox.Items.Add(loadedGroups[i].Name);
                                gateGroupBox.Items.Add(loadedGroups[i].Name);
                            }

                            if (!string.IsNullOrEmpty(prevManual))
                                manualGroupBox.Text = prevManual;
                            else
                            {
                                ClashProxyGroup guessed = NetworkGuardService.GuessBestManualGroup(loadedGroups, probeCfg);
                                if (guessed != null) manualGroupBox.Text = guessed.Name;
                            }

                            gateGroupBox.Text = string.IsNullOrEmpty(prevGate) ? NoGateOption : prevGate;
                        }
                        finally
                        {
                            manualGroupBox.EndUpdate();
                            gateGroupBox.EndUpdate();
                        }

                        SyncNodesForSelectedGroup(string.IsNullOrWhiteSpace(nodeBox.Text));

                        statusLabel.ForeColor = GuardVisuals.OkInk;
                        SetDialogBusy(false, "已连接 " + (snap.ControllerEndpoint ?? "Clash") +
                            "（端口 " + snap.MixedPort + "，读取到 " + loadedGroups.Count + " 个选择组）。");
                    }));
                }
                catch { }
            });
        }

        void SyncNodesForSelectedGroup(bool autoSelectCurrent)
        {
            string selectedGroup = manualGroupBox.Text.Trim();
            ClashProxyGroup group = loadedGroups.FirstOrDefault(g => string.Equals(g.Name, selectedGroup, StringComparison.Ordinal));
            if (group == null) return;
            string existing = nodeBox.Text.Trim();
            nodeBox.BeginUpdate();
            try
            {
                nodeBox.Items.Clear();
                if (group.All != null)
                {
                    for (int i = 0; i < group.All.Length; i++)
                        nodeBox.Items.Add(group.All[i]);
                }
                if (autoSelectCurrent || string.IsNullOrEmpty(existing))
                {
                    if (!string.IsNullOrWhiteSpace(group.Now)) nodeBox.Text = group.Now;
                }
                else
                {
                    nodeBox.Text = existing;
                }
            }
            finally
            {
                nodeBox.EndUpdate();
            }
        }

        void ProbeCurrentIp()
        {
            if (service == null || busy) return;
            int port;
            if (!int.TryParse(portBox.Text.Trim(), out port) || port <= 0 || port > 65535)
                port = detectedMixedPort;
            if (port <= 0)
            {
                statusLabel.ForeColor = GuardVisuals.WarnInk;
                statusLabel.Text = "请先填写代理端口或点击「读取 Clash」自动获取端口。";
                return;
            }
            statusLabel.ForeColor = Theme.Muted;
            SetDialogBusy(true, "正在经 127.0.0.1:" + port + " 探测当前出口 IP…");
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                ExitProbeResult res = service.ProbeExitIpDirect(port, 4500);
                if (IsDisposed) return;
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (IsDisposed) return;
                        if (res.Ok)
                        {
                            exitIpBox.Text = res.ExitIp;
                            statusLabel.ForeColor = GuardVisuals.OkInk;
                            SetDialogBusy(false, "探测成功：出口 IP " + res.ExitIp + "（延迟 " + res.LatencyMs + " ms）。");
                        }
                        else
                        {
                            statusLabel.ForeColor = GuardVisuals.DangerInk;
                            SetDialogBusy(false, "出口 IP 探测失败：" + (res.Error ?? "请确认代理端口和节点可用"));
                        }
                    }));
                }
                catch { }
            });
        }

        void SaveAndClose()
        {
            string ctrl = controllerBox.Text.Trim();
            if (!string.IsNullOrEmpty(ctrl) && !MihomoApiClient.IsSafeLoopbackUrl(ctrl))
            {
                statusLabel.ForeColor = GuardVisuals.DangerInk;
                statusLabel.Text = "控制接口仅允许本机回环 HTTP 地址（例如 http://127.0.0.1:9090）。";
                return;
            }

            int port = 0;
            if (!string.IsNullOrWhiteSpace(portBox.Text))
            {
                if (!int.TryParse(portBox.Text.Trim(), out port) || port < 0 || port > 65535)
                {
                    statusLabel.ForeColor = GuardVisuals.DangerInk;
                    statusLabel.Text = "代理端口必须是 0 到 65535 之间的整数（留空表示自动跟随）。";
                    return;
                }
            }

            string gateText = gateGroupBox.Text.Trim();
            if (string.Equals(gateText, NoGateOption, StringComparison.Ordinal)) gateText = string.Empty;
            string manualText = manualGroupBox.Text.Trim();
            if (!string.IsNullOrEmpty(gateText) && string.Equals(gateText, manualText, StringComparison.Ordinal))
            {
                statusLabel.ForeColor = GuardVisuals.DangerInk;
                statusLabel.Text = "门控组与目标代理组不能相同；如只有一个组，请将门控组选为「不使用 · 单组模式」。";
                return;
            }

            var cfg = service != null ? service.GetConfig() : new NetworkGuardConfig();
            cfg.ControllerUrl = ctrl;
            cfg.MihomoSecret = secretBox.Text.Trim();
            cfg.ExpectedPort = port;
            cfg.ExpectedProcess = processBox.Text.Trim();
            cfg.ManualGroupName = manualText;
            cfg.GateGroupName = gateText;
            cfg.LockedNodeName = nodeBox.Text.Trim();
            cfg.LockedExitIp = exitIpBox.Text.Trim();
            cfg.StrictNodeLock = strictNodeCheck.Checked;
            cfg.StrictIpLock = strictIpCheck.Checked;
            cfg.RequireRuleMode = requireRuleCheck.Checked;
            cfg.AutoUnlockEnabled = autoUnlockCheck.Checked;
            cfg.AutoEnforceStartupGuard = autoStartupCheck.Checked;
            cfg.Enabled = enableNowCheck.Checked;
            cfg.ForbiddenNodes = forbiddenBox.Text
                .Split(new[] { ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0)
                .ToList();
            cfg.Normalize();

            if (cfg.Enabled && !cfg.HasBaseline())
            {
                statusLabel.ForeColor = GuardVisuals.DangerInk;
                statusLabel.Text = "开启实时自动熔断前，请至少填写或读取一个目标代理组、锁定节点或出口 IP。";
                return;
            }

            ResultConfig = cfg;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
