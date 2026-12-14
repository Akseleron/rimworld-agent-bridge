using UnityEngine;
using Verse;

namespace AgentBridge
{
    internal static class StatusIcons
    {
        private const int Size = 32;
        private static readonly Texture2D[,] textures = Build();

        internal static void Draw(Rect rect, int variant, int phase)
        {
            var previous = GUI.color;
            try
            {
                GUI.color = Color.white;
                GUI.DrawTexture(rect, textures[variant, variant == 0 || variant == 3 ? phase : 8]);
            }
            finally { GUI.color = previous; }
        }

        private static Texture2D[,] Build()
        {
            var result = new Texture2D[6, 9];
            for (int variant = 0; variant < 6; variant++)
                for (int phase = variant == 0 || variant == 3 ? 0 : 8; phase <= 8; phase++)
                    result[variant, phase] = Build(variant, phase);
            return result;
        }

        private static Texture2D Build(int variant, int phase)
        {
            var pixels = new Color[Size * Size];
            Color color = variant == 2 || variant == 5 ? new Color(1f, 0.42f, 0.36f)
                : variant == 3 ? new Color(1f, 0.8f, 0.35f) : new Color(0.6f, 0.94f, 1f);
            for (int i = 0; i < 8; i++)
            {
                float angle = i * Mathf.PI / 4 - Mathf.PI / 2;
                var direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                var segment = color;
                segment.a = phase == 8 ? 1f : 0.4f + 0.6f * ((8 + i - phase) % 8) / 7f;
                Stroke(pixels, direction * 11, direction * 13, segment, 2.4f);
            }
            if (variant == 0)
            {
                Stroke(pixels, new Vector2(-5, 0), new Vector2(5, 0), color);
                Stroke(pixels, new Vector2(1, -4), new Vector2(5, 0), color);
                Stroke(pixels, new Vector2(1, 4), new Vector2(5, 0), color);
            }
            else if (variant == 1)
            {
                Stroke(pixels, new Vector2(-5, 0), new Vector2(-2, 3), color);
                Stroke(pixels, new Vector2(-2, 3), new Vector2(5, -4), color);
            }
            else if (variant == 2)
            {
                Stroke(pixels, new Vector2(-4, -4), new Vector2(4, 4), color);
                Stroke(pixels, new Vector2(-4, 4), new Vector2(4, -4), color);
            }
            else if (variant == 3)
            {
                Stroke(pixels, new Vector2(-4, -5), new Vector2(4, -5), color);
                Stroke(pixels, new Vector2(-4, 5), new Vector2(4, 5), color);
                Stroke(pixels, new Vector2(-4, -5), new Vector2(4, 5), color);
                Stroke(pixels, new Vector2(4, -5), new Vector2(-4, 5), color);
            }
            else if (variant == 4)
                for (int i = 0; i < 3; i++) Stroke(pixels, new Vector2(-4 + i * 4, 3), new Vector2(-4 + i * 4, 1 - i * 3), color, 2.5f);
            else
            {
                Stroke(pixels, new Vector2(0, -5), new Vector2(0, 1), color, 2.5f);
                Stroke(pixels, new Vector2(0, 5), new Vector2(0, 5), color, 2.5f);
            }
            var texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false) {
                name = "AgentBridgeStatus_" + variant + "_" + phase, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            texture.SetPixels(pixels); texture.Apply(false, true);
            return texture;
        }

        // Рисунок вычисляется один раз; контур есть только у штрихов, фон полностью прозрачный.
        private static void Stroke(Color[] pixels, Vector2 start, Vector2 end, Color color, float width = 2.2f)
        {
            Vector2 line = end - start;
            float length = line.sqrMagnitude;
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    var point = new Vector2(x + 0.5f - Size / 2f, Size / 2f - y - 0.5f);
                    float t = length == 0 ? 0 : Mathf.Clamp01(Vector2.Dot(point - start, line) / length);
                    float distance = (point - start - line * t).magnitude;
                    float core = Mathf.Clamp01(width / 2 + 0.5f - distance);
                    float outline = Mathf.Clamp01(width / 2 + 1.4f - distance);
                    if (outline <= 0) continue;
                    var stroke = Color.Lerp(new Color(0.025f, 0.045f, 0.055f), color, core);
                    stroke.a = outline * color.a;
                    int index = y * Size + x;
                    Color previous = pixels[index];
                    // Накладываем яркий штрих поверх контура соседнего, не затемняя места соединения.
                    if (previous.a > 0 && previous.grayscale > stroke.grayscale) continue;
                    float alpha = stroke.a + previous.a * (1 - stroke.a);
                    pixels[index] = alpha <= 0 ? Color.clear : new Color(
                        (stroke.r * stroke.a + previous.r * previous.a * (1 - stroke.a)) / alpha,
                        (stroke.g * stroke.a + previous.g * previous.a * (1 - stroke.a)) / alpha,
                        (stroke.b * stroke.a + previous.b * previous.a * (1 - stroke.a)) / alpha, alpha);
                }
        }
    }
}
