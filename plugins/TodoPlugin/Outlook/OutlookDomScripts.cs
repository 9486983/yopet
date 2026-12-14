namespace TodoPlugin.Outlook;

/// <summary>Outlook Web 列表抓取脚本；Alma iab 与 Edge CDP 共用。</summary>
public static class OutlookDomScripts
{
    public const string Rows =
        """
        (() => {
          const rows = [...document.querySelectorAll('[role="option"][data-convid]')];
          return JSON.stringify(rows.map(r => ({
            id: r.getAttribute('data-convid'),
            aria: r.getAttribute('aria-label') || '',
            text: r.innerText || ''
          })));
        })()
        """;

    public const string BodyText =
        """
        (() => {
          const main = document.querySelector('[role="main"]') || document.body;
          return (main.innerText || '').slice(0, 12000);
        })()
        """;

    public const string Scroll =
        """
        (() => {
          const rows = [...document.querySelectorAll('[role="option"][data-convid]')];
          if (!rows.length) return '0';
          let el = rows[rows.length - 1].parentElement;
          while (el && el.scrollHeight <= el.clientHeight + 2) el = el.parentElement;
          if (el) el.scrollBy(0, 900);
          return String(rows.length);
        })()
        """;
}
