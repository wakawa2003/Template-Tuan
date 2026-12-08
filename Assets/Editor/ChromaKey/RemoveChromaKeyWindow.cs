using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace TuanTool
{
    /// <summary>
    /// Cửa sổ xoá phông (chroma key) cho ảnh Texture2D trong Project.
    /// Mở bằng chuột phải vào ảnh → Remove Chromakey.
    /// </summary>
    public class RemoveChromaKeyWindow : EditorWindow
    {
        const string WindowTitle = "Remove Chromakey";
        const float SettingsWidth = 350f;
        const int PreviewMaxSize = 800;
        const double PreviewInterval = 0.04;

        enum OutputMode
        {
            Overwrite,
            SaveAsNew
        }

        [SerializeField] Texture2D sourceAsset;
        [SerializeField] ChromaKeySettings settings = new ChromaKeySettings();
        [SerializeField] OutputMode outputMode = OutputMode.SaveAsNew;
        [SerializeField] string newFileName = "";
        [SerializeField] bool autoDetectKey = true;

        string assetPath;
        Color32[] sourcePixels;
        int sourceWidth;
        int sourceHeight;
        Color32[] previewSource;
        int previewWidth;
        int previewHeight;
        Texture2D previewTexture;
        Texture2D originalPreviewTexture;
        Texture2D checkerTexture;
        bool previewDirty;
        double lastPreviewTime = -10;
        bool pickMode;
        bool showOriginal;
        bool canOverwrite;
        float removedRatio;
        string loadError;
        string statusMessage;
        MessageType statusType;
        Vector2 scroll;

        public static void Open(Texture2D texture)
        {
            var window = GetWindow<RemoveChromaKeyWindow>();
            window.titleContent = new GUIContent(WindowTitle);
            window.minSize = new Vector2(860f, 560f);

            // Mở lại đúng ảnh đang sửa thì giữ nguyên thiết lập đang chỉnh.
            if (texture != window.sourceAsset || window.sourcePixels == null)
                window.AssignTexture(texture, texture != window.sourceAsset);

            window.Show();
            window.Focus();
        }

        void OnEnable()
        {
            if (settings == null) settings = new ChromaKeySettings();

            checkerTexture = CreateCheckerTexture();
            EditorApplication.update -= UpdatePreviewLoop;
            EditorApplication.update += UpdatePreviewLoop;

            if (sourceAsset != null) AssignTexture(sourceAsset, false);
        }

        void OnDisable()
        {
            EditorApplication.update -= UpdatePreviewLoop;

            DestroyRuntimeTexture(previewTexture);
            DestroyRuntimeTexture(originalPreviewTexture);
            DestroyRuntimeTexture(checkerTexture);
            previewTexture = null;
            originalPreviewTexture = null;
            checkerTexture = null;
        }

        void UpdatePreviewLoop()
        {
            if (!previewDirty || previewSource == null) return;

            if (EditorApplication.timeSinceStartup - lastPreviewTime < PreviewInterval)
            {
                Repaint();
                return;
            }

            RebuildPreview();
            Repaint();
        }

        void AssignTexture(Texture2D texture, bool resetKeyColor)
        {
            sourceAsset = texture;
            sourcePixels = null;
            previewDirty = false;
            removedRatio = 0f;
            loadError = null;
            statusMessage = null;
            assetPath = null;
            canOverwrite = false;
            pickMode = false;

            if (texture == null)
            {
                Repaint();
                return;
            }

            if (!ChromaKeyTextureIO.TryGetEditableAssetPath(texture, out assetPath, out loadError))
            {
                Repaint();
                return;
            }

            canOverwrite = ChromaKeyTextureIO.CanOverwrite(assetPath);
            if (!canOverwrite && outputMode == OutputMode.Overwrite) outputMode = OutputMode.SaveAsNew;

            sourcePixels = ChromaKeyTextureIO.ReadPixels(assetPath, out sourceWidth, out sourceHeight, out loadError);
            if (sourcePixels == null)
            {
                Repaint();
                return;
            }

            if (resetKeyColor)
            {
                settings.keyColor = new Color(0f, 1f, 0f, 1f);
                if (autoDetectKey &&
                    ChromaKeyProcessor.TryDetectKeyColor(sourcePixels, sourceWidth, sourceHeight, out Color detected))
                {
                    settings.keyColor = detected;
                    SetStatus("Đã tự lấy màu nền từ viền ảnh. Đổi bằng ô màu hoặc nút Auto.", MessageType.Info);
                }
                else
                {
                    statusMessage = null;
                }

                newFileName = ChromaKeyTextureIO.DefaultNewName(assetPath);
            }

            if (string.IsNullOrEmpty(newFileName))
                newFileName = ChromaKeyTextureIO.DefaultNewName(assetPath);

            previewSource = Downsample(sourcePixels, sourceWidth, sourceHeight, PreviewMaxSize,
                out previewWidth, out previewHeight);
            BuildOriginalPreview();

            previewDirty = true;
            lastPreviewTime = -10;
            Repaint();
        }

        void OnGUI()
        {
            float previousLabelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 128f;
            try
            {
                DrawWindow();
            }
            finally
            {
                EditorGUIUtility.labelWidth = previousLabelWidth;
            }
        }

        void DrawWindow()
        {
            HandleShortcuts();

            DrawHeader();

            if (sourcePixels == null)
            {
                if (!string.IsNullOrEmpty(loadError))
                    EditorGUILayout.HelpBox(loadError, MessageType.Warning);
                else
                    EditorGUILayout.HelpBox("Chọn một ảnh Texture2D (kéo vào ô phía trên) để bắt đầu.",
                        MessageType.Info);

                DrawFooter();
                return;
            }

            using (new EditorGUILayout.HorizontalScope(GUILayout.ExpandHeight(true)))
            {
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(SettingsWidth), GUILayout.ExpandHeight(true)))
                {
                    scroll = EditorGUILayout.BeginScrollView(scroll, false, false, GUILayout.ExpandHeight(true));
                    DrawSettings();
                    EditorGUILayout.EndScrollView();
                }

                using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)))
                {
                    DrawPreview();
                }
            }

            DrawFooter();
        }

        void HandleShortcuts()
        {
            Event current = Event.current;
            if (current.type != EventType.KeyDown) return;

            if (current.keyCode == KeyCode.Escape && pickMode)
            {
                pickMode = false;
                current.Use();
                Repaint();
            }
            else if (current.keyCode == KeyCode.Return && (current.control || current.command))
            {
                Apply();
                current.Use();
            }
        }

        void DrawHeader()
        {
            var picked = (Texture2D)EditorGUILayout.ObjectField(
                new GUIContent("Ảnh", "Kéo Texture2D vào đây"), sourceAsset, typeof(Texture2D), false);

            if (picked != sourceAsset) AssignTexture(picked, true);

            if (sourcePixels == null) return;

            var importer = ChromaKeyTextureIO.GetImporter(assetPath);
            string type = importer != null ? importer.textureType.ToString() : "Texture2D";
            EditorGUILayout.LabelField($"{sourceWidth}x{sourceHeight}  •  {type}  •  {assetPath}",
                EditorStyles.miniLabel);
        }

        void DrawSettings()
        {
            EditorGUI.BeginChangeCheck();

            Section("Màu cần xoá");
            using (new EditorGUILayout.HorizontalScope())
            {
                settings.keyColor = EditorGUILayout.ColorField(GUIContent.none, settings.keyColor,
                    true, false, false, GUILayout.Width(64f));

                if (GUILayout.Button(new GUIContent("Green", "Chroma green #00FF00"),
                        EditorStyles.miniButtonMid, GUILayout.Width(52f)))
                {
                    settings.keyColor = new Color(0f, 1f, 0f, 1f);
                    previewDirty = true;
                }

                if (GUILayout.Button(new GUIContent("Blue", "Chroma blue"),
                        EditorStyles.miniButtonMid, GUILayout.Width(46f)))
                {
                    settings.keyColor = new Color(0f, 0.2f, 1f, 1f);
                    previewDirty = true;
                }

                if (GUILayout.Button(new GUIContent("Auto", "Lấy màu nền từ viền ảnh"),
                        EditorStyles.miniButtonRight, GUILayout.Width(48f)))
                {
                    AutoDetectColor();
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Toggle(pickMode, "Lấy màu từ ảnh", EditorStyles.miniButton, GUILayout.Width(130f)) != pickMode)
                {
                    pickMode = !pickMode;
                }

                GUILayout.Label("#" + ColorUtility.ToHtmlStringRGB(settings.keyColor), EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
            }

            if (pickMode)
                EditorGUILayout.HelpBox("Click vào ảnh xem trước để lấy màu. Esc để thoát.", MessageType.None);

            autoDetectKey = EditorGUILayout.Toggle(
                new GUIContent("Tự nhận màu nền", "Tự lấy màu chroma từ viền ảnh khi mở ảnh mới"), autoDetectKey);

            Section("Vùng màu");
            settings.range = EditorGUILayout.Slider(
                new GUIContent("Color Range", "Độ rộng vùng màu bị xoá"), settings.range, 0f, 1f);
            settings.feather = EditorGUILayout.Slider(
                new GUIContent("Softness", "Độ mềm của viền"), settings.feather, 0f, 0.5f);
            settings.despill = EditorGUILayout.Slider(
                new GUIContent("Despill", "Giảm màu nền phản chiếu trên viền vật thể"), settings.despill, 0f, 1f);
            settings.edgeShrink = EditorGUILayout.IntSlider(
                new GUIContent("Edge Shrink", "Ăn mòn alpha để bỏ viền rác (pixel)"), settings.edgeShrink, 0, 3);
            settings.hardEdge = EditorGUILayout.Toggle(
                new GUIContent("Hard Edge", "Alpha nhị phân 0/1, không có viền mềm"), settings.hardEdge);

            EditorGUILayout.Space(4f);
            EditorGUILayout.HelpBox(
                $"Ảnh xem trước: {removedRatio * 100f:0.0}% pixel bị xoá.\n" +
                "Chỉnh Color Range để xoá sạch nền, Softness để viền không bị răng cưa.",
                MessageType.None);

            Section("Kết quả");
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!canOverwrite))
                {
                    if (GUILayout.Toggle(outputMode == OutputMode.Overwrite, "Ghi đè ảnh gốc",
                            EditorStyles.miniButtonLeft, GUILayout.Height(22f)))
                        outputMode = OutputMode.Overwrite;
                }

                if (GUILayout.Toggle(outputMode == OutputMode.SaveAsNew, "Lưu file mới",
                        EditorStyles.miniButtonRight, GUILayout.Height(22f)))
                    outputMode = OutputMode.SaveAsNew;
            }

            if (!canOverwrite)
                EditorGUILayout.LabelField("Ảnh không phải PNG nên chỉ lưu được file mới.",
                    EditorStyles.miniLabel);

            if (outputMode == OutputMode.SaveAsNew)
            {
                newFileName = EditorGUILayout.TextField("Tên file", newFileName);
                EditorGUILayout.LabelField("→ " + ChromaKeyTextureIO.BuildNewAssetPath(assetPath, newFileName),
                    EditorStyles.miniLabel);
            }

            if (EditorGUI.EndChangeCheck())
            {
                previewDirty = true;
            }
        }

        void DrawPreview()
        {
            Rect area = GUILayoutUtility.GetRect(GUIContent.none, GUIStyle.none,
                GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true), GUILayout.MinHeight(240f));

            // Dành 1 hàng riêng cho nút bên dưới ảnh (không trộn GUILayout vào vùng ảnh).
            Rect row = new Rect(area.x, area.yMax - 20f, area.width, 20f);
            area.width = Mathf.Max(area.width, 8f);
            area.height = Mathf.Max(8f, area.height - 24f);

            EditorGUI.DrawRect(area, new Color(0.11f, 0.11f, 0.11f, 1f));

            if (previewWidth <= 0 || previewHeight <= 0) return;

            Rect image = FitRect(area, previewWidth / (float)previewHeight);
            if (image.width < 1f || image.height < 1f) return;
            if (checkerTexture != null)
                GUI.DrawTextureWithTexCoords(image, checkerTexture,
                    new Rect(0f, 0f, Mathf.Max(1f, image.width / 16f), Mathf.Max(1f, image.height / 16f)));

            Texture2D shown = showOriginal ? originalPreviewTexture : previewTexture;
            if (shown != null)
                GUI.DrawTexture(image, shown, ScaleMode.StretchToFill, true);

            DrawBorder(image);

            GUI.Label(new Rect(image.x + 6f, image.y + 4f, 220f, 18f),
                $"{sourceWidth}x{sourceHeight}", EditorStyles.whiteMiniLabel);

            if (pickMode)
            {
                var hint = new Rect(area.x + 8f, area.y + 8f, 250f, 24f);
                EditorGUI.DrawRect(hint, new Color(0f, 0f, 0f, 0.6f));
                GUI.Label(new Rect(hint.x + 6f, hint.y + 3f, hint.width, 18f),
                    "Click vào ảnh để lấy màu", EditorStyles.whiteMiniLabel);
                EditorGUIUtility.AddCursorRect(image, MouseCursor.Link);
            }

            showOriginal = GUI.Toggle(new Rect(row.x, row.y, 110f, row.height), showOriginal,
                "Xem ảnh gốc", EditorStyles.miniButton);
            GUI.Label(new Rect(row.x + 120f, row.y + 2f, row.width - 120f, row.height), "Nền caro = trong suốt",
                EditorStyles.miniLabel);

            Event current = Event.current;
            if (pickMode && current.type == EventType.MouseDown && current.button == 0 &&
                image.Contains(current.mousePosition))
            {
                PickColor(current.mousePosition, image);
                current.Use();
            }
        }

        void PickColor(Vector2 mousePosition, Rect image)
        {
            float u = Mathf.Clamp01((mousePosition.x - image.x) / image.width);
            float v = Mathf.Clamp01(1f - (mousePosition.y - image.y) / image.height);

            int x = Mathf.Clamp(Mathf.FloorToInt(u * sourceWidth), 0, sourceWidth - 1);
            int y = Mathf.Clamp(Mathf.FloorToInt(v * sourceHeight), 0, sourceHeight - 1);
            Color32 pixel = sourcePixels[y * sourceWidth + x];

            if (pixel.a < 8)
            {
                SetStatus("Pixel này trong suốt, không lấy được màu.", MessageType.Warning);
                return;
            }

            settings.keyColor = new Color(pixel.r / 255f, pixel.g / 255f, pixel.b / 255f, 1f);
            previewDirty = true;
            statusMessage = null;
            Repaint();
        }

        void DrawFooter()
        {
            if (!string.IsNullOrEmpty(statusMessage))
                EditorGUILayout.HelpBox(statusMessage, statusType);

            EditorGUILayout.Space(2f);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Reset", GUILayout.Width(70f)))
                {
                    settings.Reset();
                    pickMode = false;
                    statusMessage = null;
                    previewDirty = true;
                }

                GUILayout.FlexibleSpace();

                if (GUILayout.Button("Đóng", GUILayout.Width(70f))) Close();

                using (new EditorGUI.DisabledScope(sourcePixels == null))
                {
                    if (GUILayout.Button(new GUIContent("Apply", "Ctrl/Cmd + Enter"),
                            GUILayout.Width(140f), GUILayout.Height(26f)))
                        Apply();
                }
            }
        }

        void Apply()
        {
            if (sourcePixels == null || string.IsNullOrEmpty(assetPath)) return;

            settings.keyColor.a = 1f;

            bool overwrite = outputMode == OutputMode.Overwrite && canOverwrite;
            string targetPath = overwrite
                ? assetPath
                : ChromaKeyTextureIO.BuildNewAssetPath(assetPath, newFileName);

            if (overwrite)
            {
                if (!EditorUtility.DisplayDialog("Ghi đè ảnh gốc?",
                        $"Ghi trực tiếp lên file:\n{assetPath}\n\n" +
                        "Ảnh gốc sẽ bị thay đổi vĩnh viễn. Hãy commit (git) trước khi ghi đè.",
                        "Ghi đè", "Huỷ"))
                    return;
            }
            else if (File.Exists(targetPath))
            {
                if (!EditorUtility.DisplayDialog("File đã tồn tại",
                        $"Ghi đè file:\n{targetPath}", "Ghi đè", "Huỷ"))
                    return;
            }

            string error;
            Color32[] pixels = ChromaKeyTextureIO.ReadPixels(assetPath, out int width, out int height, out error);
            if (pixels == null)
            {
                SetStatus("Không đọc được ảnh: " + error, MessageType.Error);
                return;
            }

            Color32[] result;
            try
            {
                EditorUtility.DisplayProgressBar("Remove Chromakey", "Đang xử lý ảnh...", 0f);
                result = ChromaKeyProcessor.Process(pixels, width, height, settings,
                    progress => EditorUtility.DisplayProgressBar("Remove Chromakey", "Đang xử lý ảnh...", progress));
            }
            catch (Exception exception)
            {
                SetStatus("Lỗi khi xử lý: " + exception.Message, MessageType.Error);
                return;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            if (result == null || !ChromaKeyTextureIO.WritePng(targetPath, result, width, height, out error))
            {
                SetStatus("Không ghi được file: " + error, MessageType.Error);
                return;
            }

            if (overwrite)
            {
                AssetDatabase.ImportAsset(targetPath, ImportAssetOptions.ForceUpdate);
                // Nạp lại pixel đã xử lý nhưng giữ nguyên thiết lập đang chỉnh.
                AssignTexture(sourceAsset, false);
                SetStatus("Đã ghi đè: " + targetPath, MessageType.Info);
            }
            else
            {
                ChromaKeyTextureIO.ImportWithSourceSettings(assetPath, targetPath);
                ChromaKeyTextureIO.PingAsset(targetPath);
                SetStatus("Đã lưu ảnh mới: " + targetPath, MessageType.Info);
            }

            AssetDatabase.SaveAssets();
            Repaint();
        }

        void AutoDetectColor()
        {
            if (sourcePixels == null) return;

            if (ChromaKeyProcessor.TryDetectKeyColor(sourcePixels, sourceWidth, sourceHeight, out Color detected))
            {
                settings.keyColor = detected;
                SetStatus("Đã lấy màu nền từ viền ảnh.", MessageType.Info);
            }
            else
            {
                settings.keyColor = new Color(0f, 1f, 0f, 1f);
                SetStatus("Không thấy màu chroma ở viền ảnh, dùng chroma green mặc định.", MessageType.Warning);
            }

            previewDirty = true;
            Repaint();
        }

        void SetStatus(string message, MessageType type)
        {
            statusMessage = message;
            statusType = type;
            Repaint();
        }

        void RebuildPreview()
        {
            previewDirty = false;
            lastPreviewTime = EditorApplication.timeSinceStartup;
            if (previewSource == null) return;

            Color32[] result = ChromaKeyProcessor.Process(previewSource, previewWidth, previewHeight, settings);
            if (previewTexture == null || previewTexture.width != previewWidth || previewTexture.height != previewHeight)
            {
                DestroyRuntimeTexture(previewTexture);
                previewTexture = CreateRuntimeTexture(previewWidth, previewHeight);
            }

            previewTexture.SetPixels32(result);
            previewTexture.Apply(false, false);
            removedRatio = ChromaKeyProcessor.RemovedRatio(result);
        }

        void BuildOriginalPreview()
        {
            if (previewSource == null) return;

            if (originalPreviewTexture == null ||
                originalPreviewTexture.width != previewWidth ||
                originalPreviewTexture.height != previewHeight)
            {
                DestroyRuntimeTexture(originalPreviewTexture);
                originalPreviewTexture = CreateRuntimeTexture(previewWidth, previewHeight);
            }

            originalPreviewTexture.SetPixels32(previewSource);
            originalPreviewTexture.Apply(false, false);
        }

        static void Section(string title)
        {
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
        }

        static Rect FitRect(Rect area, float aspect)
        {
            if (aspect <= 0f) aspect = 1f;

            float width = area.width;
            float height = width / aspect;
            if (height > area.height)
            {
                height = area.height;
                width = height * aspect;
            }

            return new Rect(
                area.x + (area.width - width) * 0.5f,
                area.y + (area.height - height) * 0.5f,
                width,
                height);
        }

        static void DrawBorder(Rect rect)
        {
            var color = new Color(0f, 0f, 0f, 0.65f);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 1f), color);
            EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - 1f, rect.width, 1f), color);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, 1f, rect.height), color);
            EditorGUI.DrawRect(new Rect(rect.xMax - 1f, rect.y, 1f, rect.height), color);
        }

        static Color32[] Downsample(Color32[] source, int width, int height, int maxSize,
            out int outWidth, out int outHeight)
        {
            float scale = Mathf.Min(1f, maxSize / (float)Mathf.Max(width, height));
            outWidth = Mathf.Max(1, Mathf.RoundToInt(width * scale));
            outHeight = Mathf.Max(1, Mathf.RoundToInt(height * scale));

            if (outWidth == width && outHeight == height) return (Color32[])source.Clone();

            var result = new Color32[outWidth * outHeight];
            for (int y = 0; y < outHeight; y++)
            {
                int y0 = y * height / outHeight;
                int y1 = Mathf.Max(y0 + 1, (y + 1) * height / outHeight);

                for (int x = 0; x < outWidth; x++)
                {
                    int x0 = x * width / outWidth;
                    int x1 = Mathf.Max(x0 + 1, (x + 1) * width / outWidth);

                    float r = 0f, g = 0f, b = 0f, a = 0f;
                    int count = 0;

                    for (int sy = y0; sy < y1; sy++)
                    {
                        int row = sy * width;
                        for (int sx = x0; sx < x1; sx++)
                        {
                            Color32 pixel = source[row + sx];
                            float alpha = pixel.a / 255f;
                            r += pixel.r * alpha;
                            g += pixel.g * alpha;
                            b += pixel.b * alpha;
                            a += alpha;
                            count++;
                        }
                    }

                    if (a <= 0f || count == 0)
                    {
                        result[y * outWidth + x] = new Color32(0, 0, 0, 0);
                        continue;
                    }

                    result[y * outWidth + x] = new Color32(
                        (byte)Mathf.Clamp(Mathf.RoundToInt(r / a), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(g / a), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(b / a), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(a / count * 255f), 0, 255));
                }
            }

            return result;
        }

        static Texture2D CreateRuntimeTexture(int width, int height)
        {
            return new Texture2D(width, height, TextureFormat.RGBA32, false, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
        }

        static Texture2D CreateCheckerTexture()
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Repeat,
                name = "ChromaKeyChecker"
            };

            texture.SetPixels32(new[]
            {
                new Color32(62, 62, 62, 255), new Color32(92, 92, 92, 255),
                new Color32(92, 92, 92, 255), new Color32(62, 62, 62, 255)
            });
            texture.Apply(false, false);
            return texture;
        }

        static void DestroyRuntimeTexture(Texture2D texture)
        {
            if (texture != null) DestroyImmediate(texture);
        }

        // ───────────────────────── Menu ─────────────────────────

        [MenuItem("Assets/Remove Chromakey", false, 2001)]
        static void RemoveChromaKeyFromSelection()
        {
            Texture2D texture = GetSelectedTexture();
            if (texture == null)
            {
                EditorUtility.DisplayDialog(WindowTitle,
                    "Hãy chọn một ảnh (Texture2D) trong Project window.", "OK");
                return;
            }

            Open(texture);
        }

        [MenuItem("Assets/Remove Chromakey", true)]
        static bool ValidateRemoveChromaKeyFromSelection()
        {
            return GetSelectedTexture() != null;
        }

        [MenuItem("Tools/Chroma Key/Remove Chromakey", false, 100)]
        static void OpenChromaKeyWindow()
        {
            Open(GetSelectedTexture());
        }

        [MenuItem("CONTEXT/Image/Remove Chromakey", false, 1)]
        static void RemoveChromaKeyFromImage(MenuCommand command)
        {
            if (command.context is Image image) OpenFromSprite(image.sprite);
        }

        [MenuItem("CONTEXT/Image/Remove Chromakey", true)]
        static bool ValidateRemoveChromaKeyFromImage(MenuCommand command)
        {
            return command.context is Image image && GetSpriteTexture(image.sprite) != null;
        }

        [MenuItem("CONTEXT/RawImage/Remove Chromakey", false, 1)]
        static void RemoveChromaKeyFromRawImage(MenuCommand command)
        {
            if (command.context is RawImage rawImage) OpenFromSprite(null, rawImage.texture as Texture2D);
        }

        [MenuItem("CONTEXT/RawImage/Remove Chromakey", true)]
        static bool ValidateRemoveChromaKeyFromRawImage(MenuCommand command)
        {
            return command.context is RawImage rawImage && rawImage.texture is Texture2D;
        }

        [MenuItem("CONTEXT/SpriteRenderer/Remove Chromakey", false, 1)]
        static void RemoveChromaKeyFromSpriteRenderer(MenuCommand command)
        {
            if (command.context is SpriteRenderer renderer) OpenFromSprite(renderer.sprite);
        }

        [MenuItem("CONTEXT/SpriteRenderer/Remove Chromakey", true)]
        static bool ValidateRemoveChromaKeyFromSpriteRenderer(MenuCommand command)
        {
            return command.context is SpriteRenderer renderer && GetSpriteTexture(renderer.sprite) != null;
        }

        static void OpenFromSprite(Sprite sprite, Texture2D rawTexture = null)
        {
            Texture2D texture = rawTexture != null ? rawTexture : GetSpriteTexture(sprite);
            if (texture == null)
            {
                EditorUtility.DisplayDialog(WindowTitle,
                    "Không tìm được ảnh gốc của object này.\n" +
                    "Sprite có thể nằm trong Sprite Atlas (dùng chung texture) hoặc chưa gán ảnh.", "OK");
                return;
            }

            Open(texture);
        }

        static Texture2D GetSelectedTexture()
        {
            UnityEngine.Object active = Selection.activeObject;

            if (active is Texture2D texture) return texture;
            if (active is Sprite sprite) return GetSpriteTexture(sprite);

            return null;
        }

        static Texture2D GetSpriteTexture(Sprite sprite)
        {
            if (sprite == null) return null;

            Texture2D texture = sprite.texture;
            if (texture == null) return null;

            string spritePath = AssetDatabase.GetAssetPath(sprite);
            string texturePath = AssetDatabase.GetAssetPath(texture);

            // Sprite nằm trong Sprite Atlas (packed) thì texture là atlas dùng chung,
            // sửa vào sẽ ảnh hưởng mọi sprite khác nên không cho mở.
            if (!string.IsNullOrEmpty(spritePath) && !string.IsNullOrEmpty(texturePath) &&
                !spritePath.StartsWith(texturePath, StringComparison.Ordinal))
                return null;

            return texture;
        }
    }
}
