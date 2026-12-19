using Avalonia.Controls;
using yopet.Sdk;
using yopet.ViewModels;

namespace yopet.Views;

/// <summary>
/// 宠物图鉴入口：列出 Petdex 已安装宠物、切换宠物；工具栏支持通过 npx 安装新宠物。
/// 从 PetWindow.axaml.cs 抽出的独立流程（弹窗 + 外部进程调用），和宠物窗口本身的生命周期无关。
/// </summary>
public static class PetdexLauncher
{
    private static string T(string key) => Localization.T(key);

    public static async Task OpenAsync(Window owner, PetViewModel vm)
    {
        vm.ReloadPetdexPets();
        var pets = vm.PetdexPets;

        // 确保缩略图已生成
        foreach (var pet in pets)
            ThumbnailCache.EnsureThumbnail(pet);

        var items = pets.Select(p => new Dictionary<string, string>
        {
            ["id"] = p.Id,
            ["name"] = p.Name,
            ["thumb_path"] = ThumbnailCache.GetThumbPath(p.Id),
        }).ToList();

        var config = new ListDialogConfig
        {
            LayoutMode = ListDialogLayoutMode.CardGrid,
            Width = 300,
            Title = T("Localization.Petdex.Title"),
            Emoji = "🎮",
            CardTextKey = "name",
            CardFallbackEmoji = "🎮",
            CardImageProvider = row => row.GetValueOrDefault("thumb_path"),
            Items = items,
        };

        config.ToolbarActions.Add(new ListToolbarAction
        {
            Emoji = "⏬",
            Label = T("Localization.Petdex.Install"),
            IsPrimary = true,
            Callback = async () =>
            {
                var petName = await InputDialog.ShowAsync(owner,
                    T("Localization.Petdex.InstallPetTitle"),
                    T("Localization.Petdex.InstallPetPlaceholder"));
                if (string.IsNullOrEmpty(petName)) return;
                await InstallPetAsync(owner, vm, petName, config);
            },
        });

        try
        {
            var selected = await ListDialog.ShowAsync(owner, config);
            if (selected != null && selected.TryGetValue("id", out var petId))
            {
                // 确保弹窗完全关闭后再切换宠物
                await Task.Delay(50);
                vm.ApplyPetById(petId);
                vm.ShowReaction("✨");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Petdex] {ex}");
        }
    }

    private static async Task InstallPetAsync(
        Window owner, PetViewModel vm, string petName, ListDialogConfig config)
    {
        var output = new System.Text.StringBuilder();

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c npx --yes petdex install {petName}",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        using var proc = new System.Diagnostics.Process { StartInfo = psi };
        proc.OutputDataReceived += (_, e) => { if (e.Data != null) output.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) output.AppendLine(e.Data); };
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        vm.ShowFileDropInfo(T("Localization.PetWindow.InstallingTitle"),
            string.Format(T("Localization.PetWindow.Installing"), petName));

        var exitTask = proc.WaitForExitAsync();
        var completed = await Task.WhenAny(exitTask, Task.Delay(120_000));
        if (completed != exitTask)
        {
            proc.Kill();
            vm.ShowFileDropInfo(T("Localization.PetWindow.TimeoutTitle"),
                string.Format(T("Localization.PetWindow.InstallTimeout"), petName));
            return;
        }

        if (proc.ExitCode == 0)
        {
            vm.ShowFileDropInfo(T("Localization.PetWindow.InstalledTitle"),
                string.Format(T("Localization.PetWindow.Installed"), petName));
            vm.ReloadPetdexPets();
            config.NotifyDataChanged();
        }
        else
        {
            var err = output.ToString().Trim();
            if (err.Length > 100) err = err[..100] + "...";
            vm.ShowFileDropInfo(T("Localization.PetWindow.InstallFailedTitle"), err);
        }
    }
}
