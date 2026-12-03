using System;

internal sealed class GenerationRequest
{
    internal readonly string Prompt, NegativePrompt;
    internal readonly long Seed;
    internal readonly int Width, Height, Steps;
    internal readonly decimal Cfg;

    internal GenerationRequest(string prompt, string negativePrompt, long seed, int width, int height, int steps, decimal cfg)
    {
        if (string.IsNullOrWhiteSpace(prompt)) throw new ArgumentException("Введите промпт.");
        if (width < 64 || width > 4096 || height < 64 || height > 4096 || width % 8 != 0 || height % 8 != 0)
            throw new ArgumentException("Укажите ширину и высоту от 64 до 4096, кратные 8.");
        if (seed < -1 || seed > uint.MaxValue || steps < 1 || steps > 150 || cfg < 1 || cfg > 30)
            throw new ArgumentException("Проверьте seed, число шагов и CFG.");
        Prompt = prompt.Trim();
        NegativePrompt = negativePrompt.Trim();
        Seed = seed; Width = width; Height = height; Steps = steps; Cfg = cfg;
    }
}
