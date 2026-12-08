using System;
using UnityEngine;

namespace TuanTool
{
    /// <summary>Cấu hình xoá phông (chroma key) cho một ảnh.</summary>
    [Serializable]
    public class ChromaKeySettings
    {
        [Tooltip("Màu nền cần xoá. Mặc định là chroma green #00FF00.")]
        public Color keyColor = new Color(0f, 1f, 0f, 1f);

        [Tooltip("Độ rộng vùng màu bị xoá. Tăng nếu nền còn sót, giảm nếu mất chi tiết.")]
        [Range(0f, 1f)] public float range = 0.3f;

        [Tooltip("Độ mềm viền: alpha chuyển dần từ 0 sang 1.")]
        [Range(0f, 0.5f)] public float feather = 0.12f;

        [Tooltip("Giảm màu nền còn phản chiếu (spill) trên viền vật thể.")]
        [Range(0f, 1f)] public float despill = 0.6f;

        [Tooltip("Ăn mòn alpha để bỏ viền rác quanh vật thể (pixel).")]
        [Range(0, 3)] public int edgeShrink = 0;

        [Tooltip("Alpha nhị phân 0/1, không có viền mềm.")]
        public bool hardEdge = false;

        public void Reset()
        {
            keyColor = new Color(0f, 1f, 0f, 1f);
            range = 0.3f;
            feather = 0.12f;
            despill = 0.6f;
            edgeShrink = 0;
            hardEdge = false;
        }

        public ChromaKeySettings Clone()
        {
            return new ChromaKeySettings
            {
                keyColor = keyColor,
                range = range,
                feather = feather,
                despill = despill,
                edgeShrink = edgeShrink,
                hardEdge = hardEdge
            };
        }
    }

    /// <summary>
    /// Xoá màu nền (chroma key) dựa trên khoảng cách chroma Cb/Cr.
    /// Chỉ so sánh sắc độ nên nền xanh sáng/tối khác nhau vẫn bị xoá cùng lúc,
    /// còn vùng da / trắng / đen (chroma trung tính) được giữ nguyên.
    /// </summary>
    public static class ChromaKeyProcessor
    {
        // Cb/Cr nằm trong khoảng -0.5..0.5 nên khoảng cách lớn nhất khoảng 0.7.
        // Slider 0..1 của "Color Range" được map sang 0..0.5 cho dễ chỉnh.
        const float ChromaDistanceScale = 0.5f;
        const float Epsilon = 1e-5f;

        public static Color32[] Process(Color32[] source, int width, int height, ChromaKeySettings settings,
            Action<float> progress = null)
        {
            if (source == null || width <= 0 || height <= 0) return null;
            if (source.Length != width * height)
                throw new ArgumentException("Kích thước ảnh không khớp dữ liệu pixel.");

            var result = new Color32[source.Length];
            Process(source, result, width, height, settings, progress);
            return result;
        }

        public static void Process(Color32[] source, Color32[] result, int width, int height,
            ChromaKeySettings settings, Action<float> progress = null)
        {
            if (source == null || result == null) return;
            if (source.Length != width * height || result.Length != width * height)
                throw new ArgumentException("Kích thước ảnh không khớp dữ liệu pixel.");

            if (settings == null) settings = new ChromaKeySettings();
            var key = settings.keyColor;
            float kCb = Cb(key.r, key.g, key.b);
            float kCr = Cr(key.r, key.g, key.b);
            float keyMag = Mathf.Sqrt(kCb * kCb + kCr * kCr);

            float range = Mathf.Clamp01(settings.range) * ChromaDistanceScale;
            float feather = Mathf.Max(settings.feather * ChromaDistanceScale, 0.0008f);
            float despill = Mathf.Clamp01(settings.despill);
            bool hardEdge = settings.hardEdge;
            int shrink = Mathf.Clamp(settings.edgeShrink, 0, 8);

            float[] alphas = shrink > 0 ? new float[source.Length] : null;
            progress?.Invoke(0f);

            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    int i = row + x;
                    float alpha = KeyAlpha(source[i], kCb, kCr, range, feather, hardEdge);
                    if (alphas != null) alphas[i] = alpha;
                    else result[i] = Shade(source[i], alpha, kCb, kCr, keyMag, despill);
                }

                if (progress != null && (y & 63) == 0) progress((float)y / height);
            }

            if (alphas != null)
            {
                ShrinkAlpha(alphas, width, height, shrink);
                for (int i = 0; i < source.Length; i++)
                    result[i] = Shade(source[i], alphas[i], kCb, kCr, keyMag, despill);
            }

            progress?.Invoke(1f);
        }

        /// <summary>Tỉ lệ pixel bị xoá (alpha &lt; 50%), dùng để hiển thị thống kê.</summary>
        public static float RemovedRatio(Color32[] pixels)
        {
            if (pixels == null || pixels.Length == 0) return 0f;

            int removed = 0;
            for (int i = 0; i < pixels.Length; i++)
                if (pixels[i].a < 128) removed++;

            return removed / (float)pixels.Length;
        }

        /// <summary>
        /// Lấy màu nền từ viền ảnh: dựng histogram hướng sắc độ (Cb/Cr) của vòng viền
        /// ngoài cùng nên bỏ qua được cả độ sáng lẫn độ đậm nhạt, rồi chỉ nhận khi
        /// màu đó chiếm phần lớn viền và là chroma xanh/lục hoặc xanh dương.
        /// </summary>
        public static bool TryDetectKeyColor(Color32[] pixels, int width, int height, out Color color)
        {
            color = new Color(0f, 1f, 0f, 1f);
            if (pixels == null || width <= 0 || height <= 0) return false;

            const int bins = 64;
            var counts = new int[bins];
            var sumR = new long[bins];
            var sumG = new long[bins];
            var sumB = new long[bins];

            int ring = Mathf.Clamp(Mathf.Min(width, height) / 64, 1, 4);
            int total = 0;

            for (int y = 0; y < height; y++)
            {
                bool nearTopOrBottom = y < ring || y >= height - ring;
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    if (!nearTopOrBottom && x >= ring && x < width - ring) continue;

                    var pixel = pixels[row + x];
                    if (pixel.a < 128) continue;

                    float r = pixel.r / 255f;
                    float g = pixel.g / 255f;
                    float b = pixel.b / 255f;
                    float cb = Cb(r, g, b);
                    float cr = Cr(r, g, b);
                    float magnitude = Mathf.Sqrt(cb * cb + cr * cr);

                    // Pixel gần như trung tính thì không có "hướng" màu để gom nhóm.
                    if (magnitude < 0.02f) continue;

                    float angle = Mathf.Atan2(cr, cb) + Mathf.PI;
                    int index = Mathf.Clamp((int)(angle / (2f * Mathf.PI) * bins), 0, bins - 1);

                    counts[index]++;
                    sumR[index] += pixel.r;
                    sumG[index] += pixel.g;
                    sumB[index] += pixel.b;
                    total++;
                }
            }

            if (total < 16) return false;

            int best = 0;
            for (int i = 1; i < counts.Length; i++)
                if (counts[i] > counts[best]) best = i;

            if (counts[best] < total * 0.4f) return false;

            int count = counts[best];
            var avg = new Color(sumR[best] / (float)count / 255f,
                sumG[best] / (float)count / 255f,
                sumB[best] / (float)count / 255f, 1f);

            Color.RGBToHSV(avg, out float hue, out float saturation, out float value);
            if (saturation < 0.3f || value < 0.1f) return false;
            if (hue < 0.2f || hue > 0.75f) return false;

            color = avg;
            return true;
        }

        static float KeyAlpha(Color32 pixel, float kCb, float kCr, float range, float feather, bool hardEdge)
        {
            float r = pixel.r / 255f;
            float g = pixel.g / 255f;
            float b = pixel.b / 255f;
            float cb = Cb(r, g, b);
            float cr = Cr(r, g, b);

            float dCb = cb - kCb;
            float dCr = cr - kCr;
            float distance = Mathf.Sqrt(dCb * dCb + dCr * dCr);

            float alpha = Mathf.Clamp01((distance - range) / feather);
            if (hardEdge) alpha = alpha >= 0.5f ? 1f : 0f;
            alpha *= pixel.a / 255f;
            return alpha;
        }

        static Color32 Shade(Color32 pixel, float alpha, float kCb, float kCr, float keyMag, float despill)
        {
            float r = pixel.r / 255f;
            float g = pixel.g / 255f;
            float b = pixel.b / 255f;

            // Despill: chỉ kéo sắc độ về trung tính ở vùng alpha bán phần (viền),
            // nhờ vậy vật thể xanh lá thật vẫn giữ màu.
            if (despill > 0f && keyMag > Epsilon && alpha < 0.999f)
            {
                float y = Luma(r, g, b);
                float cb = Cb(r, g, b);
                float cr = Cr(r, g, b);
                float mag = Mathf.Sqrt(cb * cb + cr * cr);
                if (mag > Epsilon)
                {
                    float align = Mathf.Clamp01((cb * kCb + cr * kCr) / (mag * keyMag));
                    float amount = despill * align * (1f - alpha);
                    if (amount > 0f)
                    {
                        float ncb = cb * (1f - amount);
                        float ncr = cr * (1f - amount);
                        r = Mathf.Clamp01(y + 1.402f * ncr);
                        g = Mathf.Clamp01(y - 0.344136f * ncb - 0.714136f * ncr);
                        b = Mathf.Clamp01(y + 1.772f * ncb);
                    }
                }
            }

            byte a = ToByte(alpha * 255f);
            if (a == 0) return new Color32(ToByte(r * 255f), ToByte(g * 255f), ToByte(b * 255f), 0);
            return new Color32(ToByte(r * 255f), ToByte(g * 255f), ToByte(b * 255f), a);
        }

        static void ShrinkAlpha(float[] alpha, int width, int height, int radius)
        {
            if (radius <= 0) return;

            var temp = new float[alpha.Length];

            // Min filter tách 2 chiều cho nhanh (radius tối đa 8).
            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    int from = Mathf.Max(0, x - radius);
                    int to = Mathf.Min(width - 1, x + radius);
                    float min = 1f;
                    for (int i = from; i <= to; i++)
                        if (alpha[row + i] < min) min = alpha[row + i];
                    temp[row + x] = min;
                }
            }

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int from = Mathf.Max(0, y - radius);
                    int to = Mathf.Min(height - 1, y + radius);
                    float min = 1f;
                    for (int i = from; i <= to; i++)
                    {
                        float value = temp[i * width + x];
                        if (value < min) min = value;
                    }
                    alpha[y * width + x] = min;
                }
            }
        }

        static float Luma(float r, float g, float b) => 0.299f * r + 0.587f * g + 0.114f * b;
        static float Cb(float r, float g, float b) => -0.168736f * r - 0.331264f * g + 0.5f * b;
        static float Cr(float r, float g, float b) => 0.5f * r - 0.418688f * g - 0.081312f * b;

        static byte ToByte(float value) => (byte)Mathf.Clamp(Mathf.RoundToInt(value), 0, 255);
    }
}
