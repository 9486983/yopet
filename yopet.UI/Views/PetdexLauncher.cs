using Avalonia.Controls;
using yopet.Sdk;
using yopet.ViewModels;

namespace yopet.Views;

/// <summary>
/// 宠物图鉴入口：列出 Petdex 已安装宠物，左键切换、右键卸载；工具栏可在弹窗内输入名字安装新宠物。
/// 从 PetWindow.axaml.cs 抽出的独立流程（弹窗 + 外部进程调用），和宠物窗口本身的生命周期无关。
/// </summary>
public static class PetdexLauncher
{
    private static string T(string key) => Localization.T(key);

    public static async Task OpenAsync(Window owner, PetViewModel vm)
    {
        var config = new ListDialogConfig
        {
            LayoutMode = ListDialogLayoutMode.CardGrid,
            Width = 300,
            Title = T("Localization.Petdex.Title"),
            Emoji = "🎮",
            EmptyTitle = T("Localization.Petdex.NoPets"),
            EmptyDescription = T("Localization.Petdex.Hint"),
            CardTextKey = "name",
            CardFallbackEmoji = "🎮",
            CardImageProvider = row => row.GetValueOrDefault("thumb_path"),
            // 每次刷新都重新扫描磁盘：安装 / 卸载后 NotifyDataChanged 直接拿到最新列表
            DataSource = () => Task.FromResult(BuildRows(vm)),
            OnCardClick = row => Task.FromResult(SwitchPet(vm, row)),
        };
        config.ToolbarActions.Add(BuildInstallAction(vm, config));
        config.CardMenuProvider = _ => BuildCardMenu(owner, vm, config);

        try
        {
            await ListDialog.ShowAsync(owner, config);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Petdex] {ex}");
        }
    }

    /// <summary>扫描已安装宠物并生成卡片行（顺带补齐缩略图）。</summary>
    private static List<Dictionary<string, string>> BuildRows(PetViewModel vm)
    {
        vm.ReloadPetdexPets();
        return vm.PetdexPets.Select(pet =>
        {
            ThumbnailCache.EnsureThumbnail(pet);
            return new Dictionary<string, string>
            {
                ["id"] = pet.Id,
                ["name"] = pet.Name,
                ["thumb_path"] = ThumbnailCache.GetThumbPath(pet.Id),
            };
        }).ToList();
    }

    /// <summary>左键点卡片只切换宠物，图鉴窗口保持打开（返回 false 不关窗），方便连续挑选。</summary>
    private static bool SwitchPet(PetViewModel vm, Dictionary<string, string> row)
    {
        if (!row.TryGetValue("id", out var petId)) return false;

        vm.ApplyPetById(petId);
        vm.ShowReaction("✨");
        return false;
    }

    /// <summary>安装按钮：点一下在弹窗内部展开输入栏（不另开窗口），确认后走 npx petdex install。</summary>
    private static ListToolbarAction BuildInstallAction(PetViewModel vm, ListDialogConfig config) =>
        new()
        {
            Emoji = "⏬",
            Label = T("Localization.Petdex.Install"),
            IsPrimary = true,
            Type = ListToolbarActionType.InlineInput,
            InlineInput = new ListInlineInput
            {
                Label = T("Localization.Petdex.InstallPetTitle"),
                Placeholder = T("Localization.Petdex.InstallPetPlaceholder"),
                Submit = petName => InstallPetAsync(vm, config, petName),
            },
        };

    private static IEnumerable<ListCardMenuAction> BuildCardMenu(
        Window owner, PetViewModel vm, ListDialogConfig config) =>
    [
        new ListCardMenuAction
        {
            Label = T("Localization.Petdex.Uninstall"),
            Emoji = "🗑️",
            Danger = true,
            Callback = clickedRow => UninstallPetAsync(owner, vm, clickedRow, config),
        },
    ];

    /// <summary>
    /// 右键卸载：确认后删除本地宠物目录并刷新列表；删的是当前宠物时由 VM 切到剩下的第一只。
    /// 目录删除的 IO 失败在这里转成气泡提示，不让异常逃出回调。
    /// </summary>
    private static async Task UninstallPetAsync(
        Window owner, PetViewModel vm, Dictionary<string, string> row, ListDialogConfig config)
    {
        var petId = row.GetValueOrDefault("id", "");
        if (petId.Length == 0) return;
        var petName = row.GetValueOrDefault("name", petId);

        var confirmed = await ConfirmDialog.ShowAsync(owner,
            T("Localization.Petdex.UninstallTitle"),
            string.Format(T("Localization.Petdex.UninstallConfirm"), petName));
        if (!confirmed) return;

        try
        {
            if (!vm.UninstallPet(petId)) return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            vm.ShowFileDropInfo(T("Localization.Petdex.UninstallFailedTitle"), ex.Message);
            return;
        }

        config.NotifyDataChanged();
        vm.ShowFileDropInfo(T("Localization.Petdex.UninstalledTitle"),
            string.Format(T("Localization.Petdex.Uninstalled"), petName));
    }

    private static async Task InstallPetAsync(PetViewModel vm, ListDialogConfig config, string petName)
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
