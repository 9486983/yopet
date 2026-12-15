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

    /// <summary>在已打开的 Outlook Web 撰写页里点击「发送」。返回 clicked:... / waiting:... / login。</summary>
    public const string ClickSend =
        """
        (() => {
          const href = location.href || '';
          if (href.includes('login.microsoftonline.com') || href.includes('login.live.com')) return 'login';
          const selectors = [
            'button[aria-label="Send"]',
            'button[aria-label="发送"]',
            'button[data-automationid="send"]',
            'button[name="Send"]',
            '[data-testid="send"]'
          ];
          for (const selector of selectors) {
            const nodes = document.querySelectorAll(selector);
            for (const node of nodes) {
              if (node.disabled || node.getAttribute('aria-disabled') === 'true') continue;
              node.click();
              return 'clicked:' + selector;
            }
          }
          const editors = document.querySelectorAll('[contenteditable="true"], div[role="textbox"]').length;
          return 'waiting:' + editors;
        })()
        """;
}
