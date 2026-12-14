using System;

namespace AgentBridge
{
    internal static class StatusGeometry
    {
        internal static (float x, float y, float width, float height) Place(float screenWidth, float screenHeight,
            float width, float height, int position, float x, float y)
        {
            screenWidth = Math.Max(1, screenWidth); screenHeight = Math.Max(1, screenHeight);
            width = Math.Min(width, screenWidth); height = Math.Min(height, screenHeight);
            float maxX = Math.Max(0, screenWidth - width - 8), maxY = Math.Max(0, screenHeight - height - 8);
            x = float.IsFinite(x) ? Math.Clamp(x, 0, 1) : 1;
            y = float.IsFinite(y) ? Math.Clamp(y, 0, 1) : 0;
            float px = position == 4 ? x * maxX : position == 1 || position == 3 ? 8 : maxX;
            float py = position == 4 ? y * maxY : position == 2 || position == 3 ? maxY : 8;
            return (Math.Clamp(px, 0, Math.Max(0, screenWidth - width)), Math.Clamp(py, 0, Math.Max(0, screenHeight - height)), width, height);
        }
    }
}
