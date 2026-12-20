using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Slainte.EditorTools
{
    // Rebuilds an offline listening sheet from the original, dated QA captures.
    public static class SfxListeningReview
    {
        const string Folder = "Logs/Slainte-SFX-20261217";
        const string Page = "Slainte-SFX-Review.html";

#if UNITY_EDITOR
        [UnityEditor.MenuItem("Slainte/품질 검증/SFX 청취 비교")]
        static void Open()
        {
            var root = Directory.GetParent(UnityEngine.Application.dataPath).FullName;
            try
            {
                UnityEngine.Application.OpenURL(new Uri(Build(root)).AbsoluteUri);
            }
            catch (Exception e)
            {
                UnityEditor.EditorUtility.DisplayDialog("SFX 청취 비교",
                    "청취 도구를 열지 못했습니다. 12월 17일 검증 녹음 4개와 Tools/SfxReview 파일을 확인하세요.\n\n" + e.Message, "닫기");
            }
        }
#endif

        public static string Build(string root)
        {
            string dir = Path.Combine(root, Folder);
            string template = Path.Combine(root, "Tools/SfxReview");
            // The sample boundaries in player.js only apply to these exact recordings.
            string[] recordings =
            {
                Pack(dir, "01-original-solo-event.wav", "8FCED6A3E39F81B6D3ED950DFFE0A73A76C7C441A12E8BE95AC8BDEE807F4FED"),
                Pack(dir, "02-pour-A-B.wav", "99C9494EFDAD0648478A3595521410BC13F3604D8CA1C13BD345A34D9447DEA8"),
                Pack(dir, "03-garnish-hover.wav", "BF00AADAC5FCCF17D323C9FAEAB1085A78D3086A251D0B4AEFAEE205C420F595"),
                Pack(dir, "04-ice-hose.wav", "37508CE84379D55787B4AF627BD3FB0BEE1623BFF5F1A37E96276763ACF1A3CA")
            };
            string html = File.ReadAllText(Path.Combine(template, "player.template.html"))
                .Replace("/* styles */", File.ReadAllText(Path.Combine(template, "player.css")))
                .Replace("/* player */", File.ReadAllText(Path.Combine(template, "player.js")))
                .Replace("/* audio */", string.Join(",", recordings));
            string output = Path.Combine(dir, Page);
            File.WriteAllText(output, html, new UTF8Encoding(false));
            return output;
        }

        static string Pack(string dir, string name, string expected)
        {
            byte[] data = File.ReadAllBytes(Path.Combine(dir, name));
            using (var sha = SHA256.Create())
            {
                if (BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "") != expected)
                    throw new InvalidDataException(name + " 녹음이 기준 파일과 다릅니다.");
            }
            // All four files have a canonical 44-byte header, 48 kHz stereo PCM16.
            return "\"" + Convert.ToBase64String(data, 44, data.Length - 44) + "\"";
        }
    }
}
