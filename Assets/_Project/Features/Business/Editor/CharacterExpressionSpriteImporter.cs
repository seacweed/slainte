using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace Slainte.EditorTools
{
    public sealed class CharacterExpressionImportReport
    {
        public int sourceFiles;
        public int createdExpressions;
        public int overwrittenExpressions;
        public int blinkAssigned;
        public int animationsAssigned;
        public readonly List<string> warnings = new();
        public readonly List<string> errors = new();

        public string Summary()
        {
            return $"파일 {sourceFiles}개, 신규 {createdExpressions}개, "
                + $"덮어씀 {overwrittenExpressions}개, blink 연결 {blinkAssigned}개, "
                + $"애니메이션 {animationsAssigned}개, "
                + $"경고 {warnings.Count}, 오류 {errors.Count}";
        }
    }

    /// <summary>
    /// 캐릭터 스프라이트 폴더의 png 파일을 CharacterData.expressions에 자동으로 채운다.
    /// key는 파일명(확장자 제외)을 그대로 사용하며, sprite 필드만 덮어쓴다.
    /// "_closed" 파일은 별도 expression을 만들지 않고, 같은 base(및 base_left/base_right)
    /// expression의 blinkSprite에 연결한다.
    /// "이름_번호"는 단일 재생(이름_anim), "이름_번호_loop"는 반복 재생(이름_loop) 프레임으로 묶는다.
    /// defaultSprite/overlaySprite/blinkOverlaySprite는 건드리지 않는다.
    /// </summary>
    public static class CharacterExpressionSpriteImporter
    {
        private const string ClosedSuffix = "_closed";
        private const string OnceKeySuffix = "_anim";
        private const string LoopKeySuffix = "_loop";
        private static readonly Regex FramePattern = new(
            @"^(?<base>.+)_(?<index>\d{1,2})(?<loop>_loop)?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly string[] BlinkTargetSuffixes =
        {
            string.Empty, "_left", "_right",
            // 단일 재생이 끝나고 멈춘 표정도 같은 눈 감은 스프라이트로 깜빡인다.
            OnceKeySuffix, "_left" + OnceKeySuffix, "_right" + OnceKeySuffix
        };

        [MenuItem("Slainte/데이터/캐릭터 표정 스프라이트 폴더 임포트")]
        public static void ImportFromMenu()
        {
            CharacterData character = Selection.activeObject as CharacterData;
            if (character == null)
                return;

            string path = EditorUtility.OpenFolderPanel(
                "표정 스프라이트 폴더 선택",
                Application.dataPath,
                string.Empty);
            if (!string.IsNullOrWhiteSpace(path))
                Import(character, path, showDialog: true);
        }

        [MenuItem("Slainte/데이터/캐릭터 표정 스프라이트 폴더 임포트", true)]
        public static bool ValidateImportFromMenu()
        {
            return Selection.activeObject is CharacterData;
        }

        public static CharacterExpressionImportReport Import(
            CharacterData character,
            string sourceFolder,
            bool showDialog)
        {
            CharacterExpressionImportReport report = new();
            if (character == null)
            {
                report.errors.Add("대상 CharacterData가 지정되지 않았습니다.");
                Finish(report, showDialog);
                return report;
            }

            if (string.IsNullOrWhiteSpace(sourceFolder)
                || !Directory.Exists(sourceFolder))
            {
                report.errors.Add($"스프라이트 폴더를 찾을 수 없습니다: {sourceFolder}");
                Finish(report, showDialog);
                return report;
            }

            if (!TryGetAssetRelativeFolder(sourceFolder, out string relativeFolder))
            {
                report.errors.Add($"프로젝트 Assets 폴더 밖의 경로입니다: {sourceFolder}");
                Finish(report, showDialog);
                return report;
            }

            string[] files = Directory.GetFiles(
                sourceFolder,
                "*.png",
                SearchOption.TopDirectoryOnly);
            report.sourceFiles = files.Length;
            if (files.Length == 0)
            {
                report.warnings.Add("폴더 안에 png 파일이 없습니다.");
                Finish(report, showDialog);
                return report;
            }

            character.expressions ??= new List<CharacterData.ExpressionEntry>();

            // 번호가 붙은 파일이 두 장 이상 모여야 애니메이션으로 본다. 한 장뿐이면 일반 표정으로 둔다.
            HashSet<string> animationFiles = new(
                GroupFrames(files.Select(Path.GetFileNameWithoutExtension))
                    .SelectMany(group => group.fileNames),
                StringComparer.OrdinalIgnoreCase);
            Dictionary<string, Sprite> frameSprites = new(StringComparer.OrdinalIgnoreCase);
            List<(string baseKey, string fileName, Sprite sprite)> closedSources = new();
            foreach (string file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                string key = Path.GetFileNameWithoutExtension(file);
                string relativeAssetPath = relativeFolder + "/" + Path.GetFileName(file);
                Sprite sprite = AssetDatabase.LoadAssetAtPath<Sprite>(relativeAssetPath);
                if (sprite == null)
                {
                    report.warnings.Add($"Sprite를 로드하지 못했습니다: {relativeAssetPath}");
                    continue;
                }

                if (animationFiles.Contains(key))
                {
                    // Multiple 모드로 잘린 스프라이트는 프레임마다 크기가 달라 재생할 때 캐릭터가 튄다.
                    if (AssetImporter.GetAtPath(relativeAssetPath) is TextureImporter importer
                        && importer.spriteImportMode != SpriteImportMode.Single)
                    {
                        report.warnings.Add($"Sprite Mode가 Single이 아니라 프레임 크기가 어긋날 수 있습니다: {key}");
                    }

                    frameSprites[key] = sprite;
                    continue;
                }

                bool isExactlyClosed = string.Equals(key, "closed", StringComparison.OrdinalIgnoreCase);
                if (!isExactlyClosed && TryGetClosedBaseKey(key, out string baseKey))
                {
                    closedSources.Add((baseKey, key, sprite));
                    continue;
                }

                if (!isExactlyClosed && key.IndexOf("closed", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    report.warnings.Add(
                        $"'closed'가 포함되어 있지만 형식을 인식하지 못해 제외합니다: {key}");
                    continue;
                }

                GetOrCreateExpression(character, key, report).sprite = sprite;
            }

            foreach ((string baseKey, bool loop, List<string> fileNames) in GroupFrames(frameSprites.Keys))
                AssignAnimation(
                    character,
                    baseKey,
                    loop,
                    fileNames.Select(name => frameSprites[name]).ToList(),
                    report);

            foreach ((string baseKey, string fileName, Sprite sprite) in closedSources)
            {
                bool matchedAny = false;
                foreach (string suffix in BlinkTargetSuffixes)
                {
                    CharacterData.ExpressionEntry entry = FindExpression(character, baseKey + suffix);
                    if (entry == null)
                        continue;

                    entry.blinkSprite = sprite;
                    matchedAny = true;
                    report.blinkAssigned++;
                }

                if (!matchedAny)
                    report.warnings.Add(
                        $"대응하는 expression을 찾지 못해 blink 연결을 건너뜁니다: "
                        + $"{fileName} (base: {baseKey})");
            }

            EditorUtility.SetDirty(character);
            AssetDatabase.SaveAssets();
            Finish(report, showDialog);
            return report;
        }

        // 같은 이름의 프레임을 번호 순으로 묶는다. 단일 재생을 먼저 돌려줘, 정지 표정을 자동으로 만들 때
        // 반복 프레임보다 단일 재생의 마지막 프레임이 우선되게 한다.
        private static List<(string baseKey, bool loop, List<string> fileNames)> GroupFrames(
            IEnumerable<string> fileNames)
        {
            return fileNames
                .Select(name => (name, match: FramePattern.Match(name)))
                .Where(item => item.match.Success)
                .GroupBy(item => (
                    baseKey: item.match.Groups["base"].Value.ToLowerInvariant(),
                    loop: item.match.Groups["loop"].Success))
                .Where(group => group.Count() > 1)
                .OrderBy(group => group.Key.loop)
                .Select(group => (
                    group.First().match.Groups["base"].Value,
                    group.Key.loop,
                    group.OrderBy(item => int.Parse(item.match.Groups["index"].Value))
                        .Select(item => item.name)
                        .ToList()))
                .ToList();
        }

        // 단일 재생은 마지막 장이 멈춰 있을 표정(sprite)이고 그 앞 장들만 프레임이 된다.
        // 프레임의 지속 시간·오버레이는 손으로 조정하는 값이라 다시 임포트해도 순번 기준으로 유지한다.
        private static void AssignAnimation(
            CharacterData character,
            string baseKey,
            bool loop,
            List<Sprite> sprites,
            CharacterExpressionImportReport report)
        {
            Sprite restSprite = loop ? sprites[0] : sprites[^1];
            List<Sprite> frameSources = loop ? sprites : sprites.GetRange(0, sprites.Count - 1);

            CharacterData.ExpressionEntry entry = GetOrCreateExpression(
                character,
                baseKey + (loop ? LoopKeySuffix : OnceKeySuffix),
                report);
            entry.sprite = restSprite;
            entry.playMode = loop ? ExpressionPlayMode.Loop : ExpressionPlayMode.Once;

            List<ExpressionFrame> previous = entry.frames ?? new List<ExpressionFrame>();
            entry.frames = frameSources.Select((sprite, index) =>
            {
                ExpressionFrame old = index < previous.Count ? previous[index] : null;
                return new ExpressionFrame
                {
                    sprite = sprite,
                    overlaySprite = old?.overlaySprite,
                    duration = old?.SafeDuration ?? ExpressionFrame.DefaultDuration
                };
            }).ToList();
            report.animationsAssigned++;

            // 움직이지 않는 같은 표정도 따로 부를 수 있어야 하므로, 정지 표정이 없을 때만 만들어 준다.
            if (FindExpression(character, baseKey) == null)
                GetOrCreateExpression(character, baseKey, report).sprite = restSprite;
        }

        private static CharacterData.ExpressionEntry GetOrCreateExpression(
            CharacterData character,
            string key,
            CharacterExpressionImportReport report)
        {
            CharacterData.ExpressionEntry entry = FindExpression(character, key);
            if (entry != null)
            {
                report.overwrittenExpressions++;
                return entry;
            }

            entry = new CharacterData.ExpressionEntry { key = key };
            character.expressions.Add(entry);
            report.createdExpressions++;
            return entry;
        }

        private static bool TryGetClosedBaseKey(string fileNameNoExt, out string baseKey)
        {
            if (fileNameNoExt.EndsWith(ClosedSuffix, StringComparison.OrdinalIgnoreCase)
                && fileNameNoExt.Length > ClosedSuffix.Length)
            {
                baseKey = fileNameNoExt[..^ClosedSuffix.Length];
                return true;
            }

            baseKey = null;
            return false;
        }

        private static CharacterData.ExpressionEntry FindExpression(CharacterData character, string key)
        {
            return character.expressions.FirstOrDefault(
                candidate => candidate != null
                    && string.Equals(candidate.key, key, StringComparison.OrdinalIgnoreCase));
        }

        private static bool TryGetAssetRelativeFolder(string absoluteFolder, out string relativeFolder)
        {
            string projectDataPath = Application.dataPath.Replace('\\', '/');
            string normalized = absoluteFolder.Replace('\\', '/');
            if (!normalized.StartsWith(projectDataPath, StringComparison.OrdinalIgnoreCase))
            {
                relativeFolder = null;
                return false;
            }

            relativeFolder = "Assets" + normalized[projectDataPath.Length..];
            return true;
        }

        private static void Finish(CharacterExpressionImportReport report, bool showDialog)
        {
            string details = string.Join("\n", report.errors.Concat(report.warnings));
            if (report.errors.Count > 0)
                Debug.LogError($"[CharacterExpressionSpriteImporter] {report.Summary()}\n{details}");
            else if (report.warnings.Count > 0)
                Debug.LogWarning($"[CharacterExpressionSpriteImporter] {report.Summary()}\n{details}");
            else
                Debug.Log($"[CharacterExpressionSpriteImporter] PASS: {report.Summary()}");

            if (showDialog)
                EditorUtility.DisplayDialog(
                    "캐릭터 표정 스프라이트 폴더 임포트",
                    report.Summary() + (string.IsNullOrWhiteSpace(details)
                        ? string.Empty
                        : "\n\n" + details),
                    "확인");
        }
    }
}
