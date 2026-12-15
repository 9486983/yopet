using System.Text.Encodings.Web;
using System.Text.Json;

namespace TodoPlugin.Workspace;

/// <summary>工作区文件存储（票据 / 邮件 / 关联），原子写入，损坏时保留现场。</summary>
public sealed class WorkspaceStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly object _gate = new();
    private readonly string _path;

    public WorkspaceStore(string path)
    {
        _path = path ?? throw new ArgumentNullException(nameof(path));
    }

    public string Path => _path;

    public WorkspaceState Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path)) return new WorkspaceState();

                var json = File.ReadAllText(_path);
                var state = JsonSerializer.Deserialize<WorkspaceState>(json, JsonOptions) ?? new WorkspaceState();
                state.Normalize();
                return state;
            }
            catch (Exception)
            {
                try
                {
                    if (File.Exists(_path))
                        File.Move(_path, _path + ".bad-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true);
                }
                catch (Exception)
                {
                    // ignored
                }

                return new WorkspaceState();
            }
        }
    }

    public void Save(WorkspaceState state)
    {
        lock (_gate)
        {
            state.Normalize();
            var directory = System.IO.Path.GetDirectoryName(_path);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

            var json = JsonSerializer.Serialize(state, JsonOptions);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _path, true);
        }
    }
}
