using System;
using System.IO;
using Xunit;

namespace Morgott.UI.Tests
{
    // Morgott/Shell _RimAlpha (Core IVfx.Shell contract; consumer: Power staff shield bubble): off by default, so every older
    // shell (rarity, gems, shield flash) keeps its additive rim.
    public class ShellShaderTests
    {
        private static DirectoryInfo RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "art", "vfx", "Shell.shader"))) dir = dir.Parent;
            Assert.NotNull(dir);
            return dir;
        }

        private static string Shader() => File.ReadAllText(Path.Combine(RepoRoot().FullName, "art", "vfx", "Shell.shader"));

        [Fact]
        public void RimAlphaOffByDefaultAndAlphaOver()
        {
            var s = Shader();
            Assert.Contains("_RimAlpha (\"Rim opacity (0 additive rim)\", Range(0, 1)) = 0", s);
            Assert.Contains("float aR = _RimAlpha * fres * Pulse();", s);
            Assert.Contains("(s.a + (1.0 - s.a) * aR) * fade", s);
            Assert.Contains("Blend One OneMinusSrcAlpha", s);
        }

        [Fact]
        public void GemShellsKeepFlashVisibleAndFreezeQueueBeforeIceCube()
        {
            var vfx = File.ReadAllText(Path.Combine(RepoRoot().FullName, "src", "Morgott.UI", "Api", "VfxProvider.cs"));
            Assert.Contains("m.SetFloat(\"_Flash\", 1f);", vfx);
            Assert.DoesNotContain("m.SetFloat(\"_Flash\", 0f);", vfx);
            Assert.Contains("if (look == GemLook.FreezeShell) m.renderQueue = 3000;", vfx);
        }

        [Fact]
        public void WeakenedShellSurface9AndTemplateConfigured()
        {
            var s = Shader();
            Assert.Contains("// hex / weakened (9):", s);
            Assert.Contains("float3 relW", s);
            Assert.Contains("return float4(dark * a + wispCol * g, a);", s);

            var vfx = File.ReadAllText(Path.Combine(RepoRoot().FullName, "src", "Morgott.UI", "Api", "VfxProvider.cs"));
            Assert.Contains("GemLook.WeakenedShell => WeakenedShellLook(),", vfx);
            Assert.Contains("ShellLook(new Color(0.68f, 0.22f, 1f), 9f, new Color(0.62f, 0.16f, 0.96f), 0.5f)", vfx);
            Assert.Contains("m.SetFloat(\"_RimAlpha\", 0.32f);", vfx);
        }

        [Fact]
        public void WorldSeasonAndCreatureSnowCapPreventFlickerAndZFighting()
        {
            var ws = File.ReadAllText(Path.Combine(RepoRoot().FullName, "art", "vfx", "WorldSeason.shader"));
            Assert.Contains("float4 _MorgottShelterTex_TexelSize;", ws);
            Assert.Contains("t.r > 0.001 && t.g > -500.0", ws);
            Assert.Contains("float pixFootprint = max(length(dx), length(dy));", ws);
            Assert.True(ws.IndexOf("ddx(worldPos)", StringComparison.Ordinal) < ws.IndexOf("worldPos.y > 3000.0", StringComparison.Ordinal));
            Assert.Contains("if (outAlpha <= 0.0005) discard;", ws);

            var cs = File.ReadAllText(Path.Combine(RepoRoot().FullName, "art", "vfx", "CreatureSnow.shader"));
            Assert.Contains("ZTest Equal", cs);
            Assert.Contains("Offset -1, -1", cs);
            Assert.Contains("clip(i.disp - (worldMode ? 0.002 : 0.001));", cs);
        }
    }
}
