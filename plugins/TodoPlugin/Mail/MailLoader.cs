namespace TodoPlugin.Mail;

/// <summary>
/// 从配置目录收集时间窗口内的邮件，按会话（主题 + 发件人）合并，保留每个会话最新一封。
/// </summary>
public sealed class MailLoader
{
    private static readonly HashSet<string> SupportedExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".eml", ".md", ".txt" };

    private const int MaxScannedFiles = 2000;

    public IReadOnlyList<MailItem> Load(
        IReadOnlyList<string> directories,
        int windowHours,
        int maxMails,
        DateTimeOffset now,
        Action<string>? warn = null)
    {
        var windowStart = now.AddHours(-Math.Max(1, windowHours));
        var candidates = new List<(MailItem Mail, DateTimeOffset Stamp)>();

        foreach (var directory in directories.Where(Directory.Exists))
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(directory, "*.*", SearchOption.AllDirectories)
                    .Take(MaxScannedFiles);
            }
            catch (Exception ex)
            {
                warn?.Invoke($"{directory}: {ex.Message}");
                continue;
            }

            foreach (var file in files)
            {
                var extension = Path.GetExtension(file);
                if (string.Equals(extension, ".msg", StringComparison.OrdinalIgnoreCase))
                {
                    warn?.Invoke($"{Path.GetFileName(file)}: 暂不支持 .msg，请先用「邮件转 Markdown」转换");
                    continue;
                }

                if (!SupportedExtensions.Contains(extension)) continue;

                try
                {
                    var fallbackDate = new DateTimeOffset(File.GetLastWriteTime(file));
                    var mail = extension.Equals(".eml", StringComparison.OrdinalIgnoreCase)
                        ? EmlReader.Read(file)
                        : TextMailReader.Read(file, fallbackDate);

                    if (mail == null) continue;

                    var stamp = mail.Date ?? fallbackDate;
                    if (stamp < windowStart || stamp > now.AddHours(1)) continue;

                    candidates.Add((mail, stamp));
                }
                catch (Exception ex)
                {
                    warn?.Invoke($"{Path.GetFileName(file)}: 解析失败（{ex.Message}）");
                }
            }
        }

        // 同一会话只保留最新一封，避免同一串往来邮件在日报里重复出现
        var merged = new Dictionary<string, (MailItem Mail, DateTimeOffset Stamp)>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in candidates)
        {
            var key = candidate.Mail.ThreadKey;
            if (!merged.TryGetValue(key, out var existing) || candidate.Stamp > existing.Stamp)
            {
                candidate.Mail.ThreadCount = (existing.Mail?.ThreadCount ?? 0) + 1;
                merged[key] = candidate;
            }
            else
            {
                existing.Mail.ThreadCount++;
                merged[key] = existing;
            }
        }

        return merged.Values
            .OrderByDescending(item => item.Stamp)
            .Take(Math.Clamp(maxMails, 1, 200))
            .Select(item => item.Mail)
            .ToList();
    }
}
