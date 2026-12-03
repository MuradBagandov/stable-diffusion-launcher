using System;

internal enum LaunchIssue { Unknown, Vram, Ram, Gpu, Vae, Unet, Xformers, Disk, Port, Python, Permission, Model }

internal static class LaunchDiagnostics
{
    internal static LaunchIssue Classify(string line)
    {
        if (Has(line, "cuda out of memory") || Has(line, "torch.cuda.OutOfMemoryError") || Has(line, "CUDA error: out of memory"))
            return LaunchIssue.Vram;
        if (Has(line, "Torch is not able to use GPU") || Has(line, "Found no NVIDIA driver") || Has(line, "CUDA driver version is insufficient"))
            return LaunchIssue.Gpu;
        if (Has(line, "NaNs was produced in VAE")) return LaunchIssue.Vae;
        if (Has(line, "NaNs was produced in Unet")) return LaunchIssue.Unet;
        if (Has(line, "DefaultCPUAllocator: can't allocate memory") || Has(line, "paging file is too small") || Has(line, "WinError 1455"))
            return LaunchIssue.Ram;
        if (Has(line, "xFormers wasn't built with CUDA support") || Has(line, "No operator found for `memory_efficient_attention_forward`"))
            return LaunchIssue.Xformers;
        if (Has(line, "No space left on device") || Has(line, "There is not enough space on the disk") || Has(line, "WinError 112"))
            return LaunchIssue.Disk;
        if (Has(line, "Address already in use") || Has(line, "WinError 10048") || Has(line, "Cannot find empty port"))
            return LaunchIssue.Port;
        if (Has(line, "Couldn't launch python") || Has(line, "No Python at") || Has(line, "Unable to create venv"))
            return LaunchIssue.Python;
        if (Has(line, "PermissionError") || Has(line, "WinError 5]"))
            return LaunchIssue.Permission;
        if (Has(line, "SafetensorError") || Has(line, "PytorchStreamReader failed reading zip archive")) return LaunchIssue.Model;
        return LaunchIssue.Unknown;
    }

    internal static string Describe(string line) { return Describe(Classify(line)); }

    internal static string Describe(LaunchIssue issue)
    {
        switch (issue)
        {
            case LaunchIssue.Vram: return "Не хватило видеопамяти. Уменьшите размер или количество изображений за один проход.";
            case LaunchIssue.Ram: return "Не хватило оперативной или виртуальной памяти.";
            case LaunchIssue.Gpu: return "PyTorch не смог использовать GPU. Проверьте драйвер видеокарты и сборку PyTorch в этой установке.";
            case LaunchIssue.Vae: return "VAE вернул NaN. Проверьте совместимость VAE с моделью и точность вычислений.";
            case LaunchIssue.Unet: return "U-Net вернул NaN. Проверьте точность вычислений и оптимизацию внимания.";
            case LaunchIssue.Xformers: return "xFormers не смог выполнить операцию внимания.";
            case LaunchIssue.Disk: return "На диске закончилось место. Проверьте диск установки и папку загрузок моделей.";
            case LaunchIssue.Port: return "WebUI не смог занять порт. Закройте приложение, которое использует порт, или выберите другой порт.";
            case LaunchIssue.Python: return "Ошибка запуска Python или его виртуальной среды. Проверьте путь PYTHON в BAT и содержимое папки venv.";
            case LaunchIssue.Permission: return "Windows отказала в доступе. Проверьте путь и права на файл или папку, указанные в журнале.";
            case LaunchIssue.Model: return "WebUI не смог прочитать файл модели.";
            default: return null;
        }
    }

    private static bool Has(string line, string text)
    {
        return line != null && line.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
