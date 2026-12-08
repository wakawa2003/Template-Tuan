using System;
using System.IO;
using UnityEditor;
using UnityEditor.U2D.Sprites;
using UnityEngine;

namespace TuanTool
{
    /// <summary>
    /// Đọc / ghi pixel của một file ảnh trong Assets mà không cần bật Read/Write
    /// trong TextureImporter (đọc thẳng bytes trên ổ đĩa).
    /// </summary>
    public static class ChromaKeyTextureIO
    {
        /// <summary>Ảnh có sửa được file trên ổ đĩa hay không.</summary>
        public static bool TryGetEditableAssetPath(Texture2D texture, out string assetPath, out string error)
        {
            assetPath = null;
            error = null;

            if (texture == null)
            {
                error = "Chưa chọn ảnh.";
                return false;
            }

            string path = AssetDatabase.GetAssetPath(texture);
            if (string.IsNullOrEmpty(path))
            {
                error = "Ảnh này không nằm trên ổ đĩa (có thể là texture nhúng trong model).";
                return false;
            }

            if (!path.StartsWith("Assets/", StringComparison.Ordinal))
            {
                error = "Chỉ hỗ trợ ảnh nằm trong thư mục Assets/.";
                return false;
            }

            if (AssetImporter.GetAtPath(path) is not TextureImporter)
            {
                error = "Asset này không có TextureImporter nên không xử lý được.";
                return false;
            }

            if (!File.Exists(path))
            {
                error = "Không tìm thấy file ảnh: " + path;
                return false;
            }

            assetPath = path;
            return true;
        }

        /// <summary>Chỉ file PNG mới ghi đè được vì cần giữ alpha.</summary>
        public static bool CanOverwrite(string assetPath)
        {
            return !string.IsNullOrEmpty(assetPath) &&
                   assetPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
        }

        public static TextureImporter GetImporter(string assetPath)
        {
            return AssetImporter.GetAtPath(assetPath) as TextureImporter;
        }

        /// <summary>
        /// Đọc pixel gốc từ file. Ưu tiên decode thẳng file bytes (nhanh, đúng màu gốc,
        /// không cần Read/Write). Nếu định dạng không decode được (vd PSD) thì tạm bật
        /// Read/Write rồi trả lại như cũ.
        /// </summary>
        public static Color32[] ReadPixels(string assetPath, out int width, out int height, out string error)
        {
            width = 0;
            height = 0;
            error = null;

            // PSD/TIFF/EXR... không decode trực tiếp bằng ImageConversion được,
            // đi thẳng vào đường importer để khỏi log lỗi thừa.
            if (CanDecodeDirectly(assetPath))
            {
                Texture2D decoded = null;
                try
                {
                    byte[] bytes = File.ReadAllBytes(assetPath);
                    decoded = new Texture2D(2, 2, TextureFormat.RGBA32, false, false);
                    if (ImageConversion.LoadImage(decoded, bytes, false))
                    {
                        width = decoded.width;
                        height = decoded.height;
                        Color32[] pixels = decoded.GetPixels32();
                        if (pixels != null && pixels.Length == width * height) return pixels;
                    }
                }
                catch (Exception exception)
                {
                    error = exception.Message;
                }
                finally
                {
                    if (decoded != null) UnityEngine.Object.DestroyImmediate(decoded);
                }
            }

            return ReadPixelsViaImporter(assetPath, out width, out height, out error);
        }

        static bool CanDecodeDirectly(string assetPath)
        {
            string extension = Path.GetExtension(assetPath);
            return string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(extension, ".tga", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(extension, ".bmp", StringComparison.OrdinalIgnoreCase);
        }

        static Color32[] ReadPixelsViaImporter(string assetPath, out int width, out int height, out string error)
        {
            width = 0;
            height = 0;
            error = null;

            var importer = GetImporter(assetPath);
            if (importer == null)
            {
                error = "Không đọc được TextureImporter của ảnh.";
                return null;
            }

            bool restoreReadable = !importer.isReadable;
            try
            {
                if (restoreReadable)
                {
                    Debug.LogWarning("[ChromaKey] Ảnh không decode trực tiếp được, tạm bật Read/Write để đọc. " +
                                     "Pixel có thể đã bị giảm theo Max Size của TextureImporter.");
                    importer.isReadable = true;
                    importer.SaveAndReimport();
                }

                var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
                if (texture == null)
                {
                    error = "Không load được ảnh: " + assetPath;
                    return null;
                }

                width = texture.width;
                height = texture.height;
                return texture.GetPixels32();
            }
            catch (Exception exception)
            {
                error = exception.Message;
                return null;
            }
            finally
            {
                if (restoreReadable)
                {
                    var restoreImporter = GetImporter(assetPath);
                    if (restoreImporter != null)
                    {
                        restoreImporter.isReadable = false;
                        restoreImporter.SaveAndReimport();
                    }
                }
            }
        }

        public static bool WritePng(string assetPath, Color32[] pixels, int width, int height, out string error)
        {
            error = null;
            Texture2D texture = null;
            try
            {
                texture = new Texture2D(width, height, TextureFormat.RGBA32, false, false);
                texture.SetPixels32(pixels);
                texture.Apply(false, false);

                byte[] png = texture.EncodeToPNG();
                if (png == null || png.Length == 0)
                {
                    error = "Không encode được PNG.";
                    return false;
                }

                string directory = Path.GetDirectoryName(assetPath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                File.WriteAllBytes(assetPath, png);
                return true;
            }
            catch (Exception exception)
            {
                error = exception.Message;
                return false;
            }
            finally
            {
                if (texture != null) UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        /// <summary>Import file mới và copy toàn bộ thiết lập import của ảnh gốc.</summary>
        public static void ImportWithSourceSettings(string sourceAssetPath, string targetAssetPath)
        {
            AssetDatabase.ImportAsset(targetAssetPath,
                ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);

            var source = GetImporter(sourceAssetPath);
            var target = GetImporter(targetAssetPath);
            if (source == null || target == null)
            {
                Debug.LogWarning($"[ChromaKey] Không copy được import settings từ {sourceAssetPath} sang {targetAssetPath}.");
                return;
            }

            CopyTextureSettings(source, target);
            target.SaveAndReimport();

            CopySpriteSlices(source, target);
        }

        static void CopyTextureSettings(TextureImporter source, TextureImporter target)
        {
            var settings = new TextureImporterSettings();
            source.ReadTextureSettings(settings);
            target.SetTextureSettings(settings);

            target.textureCompression = source.textureCompression;
            target.compressionQuality = source.compressionQuality;
            target.crunchedCompression = source.crunchedCompression;
            target.maxTextureSize = source.maxTextureSize;
            target.filterMode = source.filterMode;
            target.anisoLevel = source.anisoLevel;
            target.wrapMode = source.wrapMode;
            target.wrapModeU = source.wrapModeU;
            target.wrapModeV = source.wrapModeV;
            target.wrapModeW = source.wrapModeW;
            target.mipmapEnabled = source.mipmapEnabled;
            target.isReadable = source.isReadable;
            target.alphaSource = source.alphaSource;
            target.sRGBTexture = source.sRGBTexture;
            target.npotScale = source.npotScale;
            target.textureShape = source.textureShape;

            // Ảnh sau khi xoá phông cần alpha đúng để viền không bị quầng.
            target.alphaIsTransparency = true;
        }

        /// <summary>Copy các slice khi ảnh gốc là sprite sheet (Sprite Mode = Multiple).</summary>
        static void CopySpriteSlices(TextureImporter source, TextureImporter target)
        {
            if (source.textureType != TextureImporterType.Sprite ||
                source.spriteImportMode != SpriteImportMode.Multiple)
                return;

            try
            {
                var factory = new SpriteDataProviderFactories();
                factory.Init();

                var sourceProvider = factory.GetSpriteEditorDataProviderFromObject(source);
                sourceProvider.InitSpriteEditorDataProvider();
                SpriteRect[] rects = sourceProvider.GetSpriteRects();
                if (rects == null || rects.Length == 0) return;

                var targetProvider = factory.GetSpriteEditorDataProviderFromObject(target);
                targetProvider.InitSpriteEditorDataProvider();
                targetProvider.SetSpriteRects(rects);
                targetProvider.Apply();

                // Apply() chỉ ghi meta; reimport để Unity tạo lại các sprite con.
                target.SaveAndReimport();
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ChromaKey] Không copy được các slice sprite: " + exception.Message);
            }
        }

        public static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;

            name = name.Trim();
            name = name.Replace('\\', '/');
            int slash = name.LastIndexOf('/');
            if (slash >= 0) name = name.Substring(slash + 1);

            if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 4);

            foreach (char invalid in Path.GetInvalidFileNameChars())
                name = name.Replace(invalid, '_');

            name = name.Trim();
            return string.IsNullOrEmpty(name) ? null : name;
        }

        public static string BuildNewAssetPath(string sourceAssetPath, string newName)
        {
            string fileName = SanitizeFileName(newName);
            if (string.IsNullOrEmpty(fileName))
                fileName = Path.GetFileNameWithoutExtension(sourceAssetPath) + "_chroma";

            string directory = Path.GetDirectoryName(sourceAssetPath);
            return Path.Combine(directory ?? "Assets", fileName + ".png").Replace('\\', '/');
        }

        public static string DefaultNewName(string assetPath)
        {
            return Path.GetFileNameWithoutExtension(assetPath) + "_chroma";
        }

        public static void PingAsset(string assetPath)
        {
            var asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(assetPath);
            if (asset == null) return;

            EditorGUIUtility.PingObject(asset);
            Selection.activeObject = asset;
        }
    }
}
