using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Slainte.EditorTools;
using Slainte.Business;
using UnityEditor;
using UnityEngine;

namespace NarrativeFlow.Editor
{
    // CSV와 그래프 에디터를 병행 사용해도 데이터가 바뀌지 않는지 확인하는 검증기. 모든 원본 CSV에 대해
    // CSV → EpisodeData(A) → 그래프 → EpisodeData(B)를 메모리에서만 수행하고 A와 B가 같은 CSV로 쓰이는지 비교한다.
    // 에셋·파일은 건드리지 않는다.
    public static class NarrativeRoundTripValidator
    {
        [MenuItem("Narrative/Validate CSV ⇄ Graph Round Trip")]
        public static void ValidateFromMenu()
        {
            bool passed = Run(out string report);
            Debug.Log("[NarrativeRoundTrip]\n" + report);
            EditorUtility.DisplayDialog(
                "CSV ⇄ Graph Round Trip",
                passed ? "모든 원본 CSV가 그래프 왕복 후에도 동일합니다." : "차이가 있습니다. Console을 확인하세요.\n\n" + Truncate(report, 900),
                "확인");
        }

        public static void RunBatchValidation()
        {
            if (!Run(out string report))
                throw new InvalidOperationException(report);
            Debug.Log("[NarrativeRoundTrip] PASS\n" + report);
        }

        public static bool Run(out string report)
        {
            StringBuilder sb = new();
            bool passed = true;
            foreach (string path in Directory.GetFiles(NarrativeAssetPaths.EpisodeSourceRoot, "*.csv"))
            {
                bool ok = ValidateCsv(Path.GetFileName(path), File.ReadAllText(path, Encoding.UTF8), out string line);
                passed &= ok;
                sb.AppendLine(line);
            }
            passed &= ValidateRecipeList(out string recipeReport);
            sb.AppendLine(recipeReport);
            passed &= ValidateQuestHandover(out string handoverReport);
            sb.AppendLine(handoverReport);
            report = sb.ToString();
            return passed;
        }

        private static bool ValidateQuestHandover(out string line)
        {
            const string csv = "#META\nepisodeId,episodeTitle,firstNodeId,chapterId\nhandover,Test,1,Sector0\n"
                + "#NODES\nnodeId,speakerKey,overrideSpeakerName,text,nextNodeId,requiresCrafting,craftingTicketKey,craftingOrderTarget,craftingPaymentEnabled\n"
                + "1,,,,,true,,quest_bottle,true\n2,,,delivered,,,,,\n"
                + "#NODE_CRAFTING_BRANCHES\nnodeId,result,nextNodeId,flag,varChanges\n1,Good,2,delivered,\n";
            foreach (string id in new[] { "quest_missing", "quest_bottle|rec_001", "rec_001|quest_bottle" })
            {
                var invalid = EpisodeCsvCodec.Read(csv.Replace("quest_bottle", id));
                if (!invalid.Succeeded) continue;
                UnityEngine.Object.DestroyImmediate(invalid.Data);
                line = "FAIL 잘못된 건네기 대상 허용 " + id;
                return false;
            }
            var valid = EpisodeCsvCodec.Read(csv);
            bool unpaid = valid.Succeeded && valid.Data.nodes.Count == 2
                && !valid.Data.nodes[0].craftingPaymentEnabled
                && valid.Data.nodes[0].GetNextNodeId(CraftingJobResult.Good) == "2";
            if (valid.Data != null) UnityEngine.Object.DestroyImmediate(valid.Data);
            if (!unpaid)
            {
                line = "FAIL 퀘스트 아이템 건네기 주문의 지급 설정 또는 성공 경로 오류 " + valid.Error;
                return false;
            }
            return ValidateCsv("handover", csv, out line);
        }

        private static bool ValidateRecipeList(out string line)
        {
            const string target = "rec_001|rec_005";
            const string csv = "#META\nepisodeId,episodeTitle,firstNodeId,chapterId\nanswers,Test,1,Sector0\n"
                + "#NODES\nnodeId,speakerKey,overrideSpeakerName,text,nextNodeId,requiresCrafting,craftingTicketKey,craftingOrderTarget\n"
                + "1,,,,,true,," + target + "\n2,,,over,,,,\n3,,,under,,,,\n"
                + "#NODE_CRAFTING_BRANCHES\nnodeId,result,nextNodeId,flag,varChanges\n"
                + "1,Over,2,tooMuch,\n1,Under,3,tooLittle,\n";
            var node = new EpisodeNode { requiresCrafting = true, craftingOrderTarget = target };
            node.SetNextNodeId(CraftingJobResult.MidWrongMenu, "mid");
            if (!EpisodeCraftingBridge.TryBuildRequest(node, "answers", out var request)
                || request.requestedRecipeId != target || request.requestedTags.Count != 0
                || node.GetNextNodeId(CraftingJobResult.Over) != "mid")
            {
                line = "FAIL 복수 정답 주문 또는 기존 분기 대체 오류";
                return false;
            }
            foreach (string invalid in new[] { "rec_001|rec_1001", "rec_001|", "rec_001|rec_001", "rec_001|씁쓸함" })
            {
                var rejected = EpisodeCsvCodec.Read(csv.Replace(target, invalid));
                if (!rejected.Succeeded) continue;
                UnityEngine.Object.DestroyImmediate(rejected.Data);
                line = "FAIL 잘못된 정답 허용 " + invalid;
                return false;
            }
            return ValidateCsv("answers", csv, out line);
        }

        private static bool ValidateCsv(string name, string csv, out string line)
        {
            EpisodeCsvCodec.ReadResult read = EpisodeCsvCodec.Read(csv);
            if (!read.Succeeded)
            {
                line = $"FAIL {name}: {read.Error}";
                return false;
            }

            EpisodeData original = read.Data;
            EpisodeDataImporter.BuildResult built = EpisodeDataImporter.Build(original);
            CompileReport compile = new();
            EpisodeData roundTripped = EpisodeDataCompiler.Build(built.Graph, compile);
            try
            {
                string expected = Canonical(original);
                string actual = Canonical(roundTripped);
                if (compile.HasErrors)
                {
                    line = $"FAIL {original.episodeId}: 컴파일 오류 {string.Join(" / ", compile.Errors)}";
                    return false;
                }

                if (expected == actual)
                {
                    line = $"OK   {original.episodeId} (블록 {built.Graph.Nodes.Count}, 노드 {original.nodes.Count})";
                    return true;
                }

                line = $"DIFF {original.episodeId}: {FirstDifference(expected, actual)}";
                return false;
            }
            finally
            {
                foreach (NodeDataSO node in built.Graph.Nodes)
                    UnityEngine.Object.DestroyImmediate(node);
                UnityEngine.Object.DestroyImmediate(built.Graph);
                UnityEngine.Object.DestroyImmediate(original);
                UnityEngine.Object.DestroyImmediate(roundTripped);
            }
        }

        // 실행 결과가 같은 표현 차이를 없앤 비교용 CSV: 노드 ID 순 정렬, 중복 ID는 런타임처럼 첫 노드만,
        // 제조 결과는 결과 순, 플래그 하나짜리 OR 조건은 AND와 동일하게 취급.
        private static string Canonical(EpisodeData data)
        {
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
            data.nodes = data.nodes
                .Where(n => n != null && seen.Add(n.nodeId))
                .OrderBy(n => n.nodeId, StringComparer.Ordinal)
                .ToList();
            foreach (EpisodeNode node in data.nodes)
            {
                // 제조 노드가 아니면 런타임이 제조 필드를 읽지 않으므로(CSV에 남은 흔적) 비교에서 제외한다.
                if (!node.requiresCrafting)
                {
                    node.craftingPaymentEnabled = false;
                    node.craftingPaymentCurrency = Slainte.Economy.GameCurrency.Money;
                    node.craftingPaymentMultiplier = 1f;
                    node.craftingOrderType = Slainte.Bartending.CocktailOrderType.EpisodeOrder;
                    node.craftingOrderTarget = string.Empty;
                    node.craftingTicketKey = string.Empty;
                }
                node.craftingOutcomes = node.craftingOutcomes.OrderBy(o => o.result).ToList();
            }
            return EpisodeCsvCodec.Write(data);
        }

        private static string FirstDifference(string expected, string actual)
        {
            string[] a = expected.Split('\n');
            string[] b = actual.Split('\n');
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
            {
                if (a[i] != b[i])
                    return $"줄 {i + 1}\n    CSV  : {a[i].Trim()}\n    그래프: {b[i].Trim()}";
            }
            return $"줄 수 차이 {a.Length} / {b.Length}";
        }

        private static string Truncate(string text, int max) =>
            text.Length <= max ? text : text.Substring(0, max) + "...";
    }
}
