using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PulseDeck.Core;
using Xunit;

namespace PulseDeck.Tests
{
    /// <summary>Chaque profil livré doit passer la validation du serveur sans perdre de widget ni d'action,
    /// rester dans sa grille et ne pas avoir de widgets qui se chevauchent.</summary>
    public class BuiltinTemplateTests
    {
        private static string TemplatesDir()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "templates", "gaming-paysage.json"))) dir = dir.Parent;
            Assert.NotNull(dir);
            return Path.Combine(dir.FullName, "templates");
        }

        public static IEnumerable<object[]> Files() =>
            Directory.GetFiles(TemplatesDir(), "*.json").Select(f => new object[] { Path.GetFileName(f) });

        [Fact]
        public void AtLeastFourteenProfiles() => Assert.True(Files().Count() >= 14);

        [Theory]
        [MemberData(nameof(Files))]
        public void ProfileIsValid(string file)
        {
            Assert.True(TemplateStore.IsValidId(Path.GetFileNameWithoutExtension(file)));
            var raw = Json.ParseObject(File.ReadAllText(Path.Combine(TemplatesDir(), file)));
            var clean = TemplateStore.Sanitize(raw);
            var rawWidgets = ((List<object>)raw.Get("widgets")).OfType<JObj>().ToList();
            var widgets = ((List<object>)clean.Get("widgets")).OfType<JObj>().ToList();
            Assert.Equal(rawWidgets.Count, widgets.Count);
            int cols = (int)clean.Obj("grid").Num("columns"), rows = (int)clean.Obj("grid").Num("rows");
            var used = new HashSet<(int, int)>();
            for (int i = 0; i < widgets.Count; i++)
            {
                var w = widgets[i];
                // la validation ne doit rien rogner (position, taille, identifiant)
                foreach (var k in new[] { "x", "y", "w", "h" }) Assert.Equal(rawWidgets[i].Num(k), w.Num(k));
                Assert.Equal(rawWidgets[i].Str("id"), w.Str("id"));
                if (w.Str("type") == "button") Assert.NotNull(w.Obj("options").Obj("action"));
                for (int x = (int)w.Num("x"); x < w.Num("x") + w.Num("w"); x++)
                    for (int y = (int)w.Num("y"); y < w.Num("y") + w.Num("h"); y++)
                    {
                        Assert.True(x < cols && y < rows, $"{w.Str("id")} hors de la grille");
                        Assert.True(used.Add((x, y)), $"{w.Str("id")} chevauche un autre widget");
                    }
            }
        }
    }
}
