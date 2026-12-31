using System;
using System.Collections.Generic;
using System.IO;
using Slainte.Bartending;
using UnityEditor;
using UnityEngine;

namespace Slainte.Editor
{
    /// <summary>
    /// Keeps the supplied bartending art byte dimensions intact at import time.
    /// Runtime layout may scale a SpriteRenderer/Image, but the source texture is
    /// never cropped, re-encoded, or downsampled by this importer.
    /// </summary>
    public sealed class BartendingArtImportPostprocessor : AssetPostprocessor
    {
        public const string BottleRoot = BartendingAssetPaths.BottleArtRoot;
        public const string GlassRoot = BartendingAssetPaths.GlassArtRoot;
        public const string LegacyGlassRoot = BartendingAssetPaths.LegacyGlassArtRoot;
        public const string ToolCabinetRoot = BartendingAssetPaths.ToolCabinetArtRoot;

        private void OnPreprocessTexture()
        {
            if (!IsManagedTexture(assetPath))
                return;

            TextureImporter importer = (TextureImporter)assetImporter;
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.spritePixelsPerUnit = BartendingArtFrame.PixelsPerUnit;
            importer.mipmapEnabled = false;
            importer.alphaIsTransparency = true;
            importer.isReadable = false;
            importer.npotScale = TextureImporterNPOTScale.None;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.filterMode = FilterMode.Bilinear;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.crunchedCompression = false;
            int maxTextureSize = IsToolCabinetBackground(assetPath) ? 4096 : BartendingArtFrame.MaximumWidth;
            importer.maxTextureSize = maxTextureSize;

            TextureImporterSettings spriteSettings = new TextureImporterSettings();
            importer.ReadTextureSettings(spriteSettings);
            spriteSettings.spriteMeshType = SpriteMeshType.FullRect;
            spriteSettings.spriteGenerateFallbackPhysicsShape = false;
            importer.SetTextureSettings(spriteSettings);

            ApplyUncompressedPlatform(importer, "Standalone", maxTextureSize);
            ApplyUncompressedPlatform(importer, "WebGL", maxTextureSize);
        }

        private static void ApplyUncompressedPlatform(
            TextureImporter importer,
            string platform,
            int maxTextureSize)
        {
            TextureImporterPlatformSettings settings = importer.GetPlatformTextureSettings(platform);
            settings.name = platform;
            settings.overridden = true;
            settings.maxTextureSize = maxTextureSize;
            settings.resizeAlgorithm = TextureResizeAlgorithm.Mitchell;
            settings.format = TextureImporterFormat.Automatic;
            settings.textureCompression = TextureImporterCompression.Uncompressed;
            settings.crunchedCompression = false;
            importer.SetPlatformTextureSettings(settings);
        }

        public static bool IsManagedTexture(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            string normalized = path.Replace('\\', '/');
            return normalized.StartsWith(BottleRoot, StringComparison.Ordinal)
                || normalized.StartsWith(GlassRoot, StringComparison.Ordinal)
                || normalized.StartsWith(LegacyGlassRoot, StringComparison.Ordinal)
                || normalized.StartsWith(ToolCabinetRoot, StringComparison.Ordinal);
        }

        private static bool IsToolCabinetBackground(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            string normalized = path.Replace('\\', '/');
            return string.Equals(
                normalized,
                ToolCabinetRoot + "tool_cabinet.png",
                StringComparison.Ordinal);
        }
    }

    public static class BartendingArtContractValidator
    {
        // base, _blank, _in, _dis
        private const int BottleVariantsPerName = 4;

        private static readonly string[] BottleTriplets =
        {
            "beatha",
            "bless",
            "breezevodka",
            "burnhambourbon",
            "coffeepowder",
            "cotton",
            "hectar",
            "johnnydogs",
            "minutefizz",
            "nanangna",
            "siltrop",
            "slop",
            "syntheticlemon",
            "tropicaljuice"
        };

        private static readonly string[] GlassFiles =
        {
            "cocktail_back_line.png",
            "cocktail_back_white.png",
            "cocktail_front_line.png",
            "cocktail_front_white.png",
            "cocktail_in.png",
            "cocktail_dis.png",
            "highball_back_line.png",
            "highball_back_white.png",
            "highball_front_color.png",
            "highball_front_white.png",
            "highball_in.png",
            "highball_dis.png",
            "hurricane_back_line.png",
            "hurricane_back_white.png",
            "hurricane_front_line.png",
            "hurricane_front_white.png",
            "hurricane_in.png",
            "hurricane_dis.png",
            "rock_back_line.png",
            "rock_back_white.png",
            "rock_front_line.png",
            "rock_front_white.png",
            "rock_in.png",
            "rock_dis.png"
        };

        private static readonly string[] ToolFiles =
        {
            "barspoon.png", "barspoon_in.png", "barspoon_dis.png",
            "jigger_back.png", "jigger_front.png", "jigger_in.png", "jigger_dis.png",
            "cobbler_cup_back_line.png", "cobbler_cup_back_white.png",
            "cobbler_cup_front_line.png", "cobbler_cup_front_white.png",
            "cobbler_strainer.png", "cobbler_lid.png", "cobbler_in.png", "cobbler_dis.png",
            "bucket_back.png", "bucket_front_0.png", "bucket_front_1.png", "bucket_front_2.png",
            "bucket_front_3.png", "bucket_front_4.png", "bucket_front_5.png", "bucket_front_6.png"
        };

        private static int ExpectedTextureCount =>
            BottleTriplets.Length * BottleVariantsPerName + GlassFiles.Length + ToolFiles.Length;

        [MenuItem("Tools/Slainte/Validate Bartending Art Contract")]
        public static void ValidateFromMenu()
        {
            ValidateAllOrThrow();
            Debug.Log($"[BartendingArt] {ExpectedTextureCount} full sprites validated, including shelf art. "
                + "Changing a silhouette also requires a separate collision profile check.");
        }

        public static void ValidateAllOrThrow()
        {
            List<string> failures = new List<string>();
            int validated = 0;

            foreach (string name in BottleTriplets)
            {
                validated += ValidateTexture(
                    BartendingArtImportPostprocessor.BottleRoot + name + ".png",
                    failures);
                validated += ValidateTexture(
                    BartendingArtImportPostprocessor.BottleRoot + name + "_blank.png",
                    failures);
                validated += ValidateTexture(
                    BartendingArtImportPostprocessor.BottleRoot + name + "_in.png",
                    failures);
                validated += ValidateTexture(
                    BartendingArtImportPostprocessor.BottleRoot + name + "_dis.png",
                    failures);
            }

            validated += ValidateCabinetSprites(failures);

            if (validated != ExpectedTextureCount)
                failures.Add($"Expected {ExpectedTextureCount} textures but validated {validated}.");

            if (failures.Count > 0)
                throw new InvalidOperationException(
                    "Bartending art contract failed:\n- " + string.Join("\n- ", failures));
        }

        internal static int ValidateCabinetSprites(List<string> failures)
        {
            int validated = 0;
            foreach (string file in GlassFiles)
                validated += ValidateTexture(BartendingAssetPaths.GlassArtRoot + file, failures);
            foreach (string file in ToolFiles)
                validated += ValidateTexture(BartendingAssetPaths.ToolArtRoot + file, failures);
            return validated;
        }

        private static int ValidateTexture(string path, List<string> failures)
        {
            if (!File.Exists(Path.GetFullPath(path)))
            {
                failures.Add(path + " is missing.");
                return 0;
            }

            TextureImporter importer = AssetImporter.GetAtPath(path) as TextureImporter;
            Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            Sprite sprite = AssetDatabase.LoadAssetAtPath<Sprite>(path);

            if (importer == null || texture == null || sprite == null)
            {
                failures.Add(path + " is not imported as a single Sprite texture.");
                return 0;
            }

            importer.GetSourceTextureWidthAndHeight(out int width, out int height);
            if (!BartendingArtFrame.IsSupported(new Vector2(width, height)))
                failures.Add($"{path} is {width}x{height}. Expected {BartendingArtFrame.Width}–"
                    + $"{BartendingArtFrame.MaximumWidth} pixels wide and {BartendingArtFrame.Height} high.");
            if (texture.width != width || texture.height != height
                || sprite.rect != new Rect(0f, 0f, width, height) || sprite.textureRect != sprite.rect)
                failures.Add(path + " is resized, cropped or sliced instead of preserving the complete source.");
            if (sprite.pivot != sprite.rect.size * .5f
                || !Mathf.Approximately(sprite.pixelsPerUnit, BartendingArtFrame.PixelsPerUnit))
                failures.Add(path + " must retain its centered pivot and 100 pixels per unit.");

            TextureImporterSettings spriteSettings = new TextureImporterSettings();
            importer.ReadTextureSettings(spriteSettings);

            if (importer.spriteImportMode != SpriteImportMode.Single
                || spriteSettings.spriteMeshType != SpriteMeshType.FullRect
                || importer.mipmapEnabled
                || importer.npotScale != TextureImporterNPOTScale.None
                || importer.textureCompression != TextureImporterCompression.Uncompressed
                || spriteSettings.spriteGenerateFallbackPhysicsShape)
            {
                failures.Add(path + " has import settings that can alter size, canvas, or collision behavior.");
            }

            return 1;
        }
    }
}
