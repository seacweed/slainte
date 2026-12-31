using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Slainte.Bartending.EditorTools
{
    // Keep sheet exports isolated from the legacy importer, which also archives removed assets.
    public static class SectorRecipeImporter
    {
        private const string Folder = "Assets/Resources/" + SectorRecipeData.Root;
        private static readonly string[] Names = { "Ingredients", "Recipes", "Mixes" };
        private static readonly string[] Tabs = { "재료_섹터0", "레시피_섹터0", "레시피_재료_섹터0" };

        [MenuItem("Slainte/Bartending/섹터 0 CSV 가져오기")]
        private static void Import()
        {
            string source = EditorUtility.OpenFolderPanel("섹터 0 재료·레시피·배합 CSV 폴더", "", "");
            if (source.Length == 0) return;
            var files = Directory.GetFiles(source, "*.csv");
            var input = new string[Names.Length];
            for (int i = 0; i < input.Length; i++)
            {
                string file = files.SingleOrDefault(p =>
                {
                    string name = Path.GetFileNameWithoutExtension(p);
                    return name == Names[i] || name == Tabs[i] || name.EndsWith(" - " + Tabs[i], StringComparison.Ordinal);
                });
                if (file == null) throw new InvalidDataException("찾을 수 없는 CSV " + Tabs[i]);
                input[i] = File.ReadAllText(file);
            }
            var normalized = Normalize(input);
            var data = SectorRecipeData.Parse(ItemDefCatalog.LoadFromResources(), normalized[0], normalized[1], normalized[2]);
            // A partial export must never replace the published menu.
            if (data.Recipes.Count != 18 || data.Recipes.Recipes.Count(r => r.appearsInRecipeBook) != 10)
                throw new InvalidDataException("섹터 0 레시피 18개와 공개 10개를 확인하세요.");
            for (int i = 0; i < Names.Length; i++)
                File.WriteAllText(Folder + Names[i] + ".csv", normalized[i], new UTF8Encoding(false));
            AssetDatabase.Refresh();
            Debug.Log("섹터 0 CSV 가져오기 완료. 주문 18종, 공개 10종.");
        }

        // Google Sheets exports omit cell colours and the persistent Unity IDs.
        // Fill only missing columns by stable ID so an export can be imported repeatedly.
        internal static string[] Normalize(string[] input)
        {
            var output = new string[3];
            for (int i = 0; i < Names.Length; i++)
            {
                string reference = File.ReadAllText(Folder + Names[i] + ".csv");
                var defaults = CsvTable.Parse(reference).ToDictionary(row => row.Get("ID"));
                string[] columns = reference.Split('\n')[0].Trim().Split(',');
                var lines = new List<string> { string.Join(",", columns) };
                foreach (var row in CsvTable.Parse(input[i].TrimStart('\uFEFF')))
                {
                    if (i == 0 && row.Get("Name") == "") continue;
                    string id = row.Get("ID");
                    if (!defaults.TryGetValue(id, out var existing))
                        throw new InvalidDataException("알 수 없는 섹터 0 ID " + id);
                    string Value(string key)
                    {
                        string value = row.Get(key);
                        if (key == "기존 ID" || key == "레시피북 노출 여부" || key == "기본/더블 짝")
                            return row.Get(key, existing.Get(key));
                        if (i == 2 && (id == "rec_015" || id == "rec_016") && key == "재료1 용량"
                            && value == "30" && row.Get("재료").Contains("60ml"))
                        {
                            Debug.LogWarning($"{id} 배합 설명에 따라 브리즈 더블을 60ml로 가져옵니다.");
                            return "60";
                        }
                        return value;
                    }
                    lines.Add(string.Join(",", columns.Select(k => Quote(Value(k)))));
                }
                output[i] = string.Join("\n", lines) + "\n";
            }
            return output;
        }

        private static string Quote(string s) => s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0 ? s
            : "\"" + s.Replace("\"", "\"\"") + "\"";
    }
}
