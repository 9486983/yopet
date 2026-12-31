using yopet.Services.DependencyInjection;
using yopet.Core.Interfaces;
using yopet.Core.Models;
using yopet.Services.Configuration;

namespace yopet.Services.Petdex;

/// <summary>
/// Petdex 宠物加载器 —— 扫描本地 ~/.codex/pets/ 和 ~/.petdex/pets/
/// </summary>
[AutoRegister]
public class PetdexService : IPetdexService
{
    private static readonly string[] DefaultRoots =
    [
        Path.Combine(AppPaths.HomeDirectory, ".codex", "pets"),
        Path.Combine(AppPaths.HomeDirectory, ".petdex", "pets"),
    ];

    private readonly IReadOnlyList<string> _roots;

    public PetdexService() : this(DefaultRoots)
    {
    }

    /// <summary>指定宠物根目录（测试用，避免碰本机 ~/.codex / ~/.petdex）。</summary>
    public PetdexService(IReadOnlyList<string> roots) => _roots = roots;

    /// <summary>获取本地已安装的所有宠物 ID（去重）</summary>
    public List<string> GetInstalledPetIds()
    {
        var ids = new HashSet<string>();
        foreach (var root in _roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (var dir in Directory.GetDirectories(root))
            {
                var name = Path.GetFileName(dir);
                if (name != null && File.Exists(Path.Combine(dir, "pet.json")))
                    ids.Add(name);
            }
        }
        return ids.OrderBy(id => id).ToList();
    }

    /// <summary>加载指定宠物的 manifest（扫描所有根目录）</summary>
    public PetdexManifest? LoadManifest(string petId)
    {
        foreach (var root in _roots)
        {
            var path = Path.Combine(root, petId, "pet.json");
            if (!File.Exists(path)) continue;
            try
            {
                var json = File.ReadAllText(path);
                return System.Text.Json.JsonSerializer.Deserialize<PetdexManifest>(json);
            }
            catch { return null; }
        }
        return null;
    }

    /// <summary>获取 spritesheet 文件路径（优先 webp 再 png）</summary>
    public string? GetSpritesheetPath(string petId)
    {
        foreach (var root in _roots)
        {
            var petDir = Path.Combine(root, petId);
            if (!Directory.Exists(petDir)) continue;

            // 先查 pet.json 里声明的路径
            var manifest = LoadManifest(petId);
            if (manifest != null && !string.IsNullOrEmpty(manifest.SpritesheetPath))
            {
                var resolved = Path.Combine(petDir, manifest.SpritesheetPath);
                if (File.Exists(resolved)) return resolved;
            }

            // 回退到标准文件名
            var webp = Path.Combine(petDir, "spritesheet.webp");
            if (File.Exists(webp)) return webp;
            var png = Path.Combine(petDir, "spritesheet.png");
            if (File.Exists(png)) return png;
        }
        return null;
    }

    /// <summary>将宠物加载为 PetDefinition</summary>
    public PetDefinition? ToPetDefinition(string petId)
    {
        var manifest = LoadManifest(petId);
        if (manifest == null) return null;
        var spritePath = GetSpritesheetPath(petId);
        if (string.IsNullOrEmpty(spritePath)) return null;

        return new PetDefinition
        {
            Id = $"petdex:{petId}",
            Name = manifest.DisplayName,
            Description = manifest.Description,
            SpritesheetPath = spritePath,
            FrameWidth = manifest.FrameWidth,
            FrameHeight = manifest.FrameHeight,
            Columns = manifest.Columns,
            Rows = manifest.Rows,
            FrameDurationMs = manifest.FrameDurationMs,
            AnimationStates = [],
        };
    }

    /// <summary>
    /// 卸载宠物：删除所有根目录下它的目录（同一个 id 可能两个根目录都装了）。
    /// petId 通常来自目录名，这里仍拒绝带路径分隔符或 .. 的输入，避免越界删除。
    /// 目录删除失败（占用 / 无权限）时抛出 IO 或权限异常，由调用方提示用户。
    /// </summary>
    public bool UninstallPet(string petId)
    {
        if (!IsPlainPetId(petId)) return false;

        var removed = false;
        foreach (var root in _roots)
        {
            var petDirectory = Path.Combine(root, petId);
            if (!Directory.Exists(petDirectory)) continue;
            Directory.Delete(petDirectory, recursive: true);
            removed = true;
        }
        return removed;
    }

    private static bool IsPlainPetId(string petId) =>
        !string.IsNullOrWhiteSpace(petId)
        && petId is not "." and not ".."
        && petId.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && petId.IndexOfAny(['/', '\\']) < 0;
}
