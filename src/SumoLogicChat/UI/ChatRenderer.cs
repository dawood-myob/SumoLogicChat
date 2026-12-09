using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using SumoLogicChat.Models;

namespace SumoLogicChat.UI;

public static class ChatRenderer
{
    // HTML is disabled so log content echoed by the model can never inject markup/script into the chat view.
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions().DisableHtml().Build();

    private static readonly Regex Citation = new(@"\[(S\d+(?:-\d+)?(?:\s*[,;]\s*S\d+(?:-\d+)?)*)\]", RegexOptions.Compiled);

    public const string Shell = """
    <!DOCTYPE html><html><head><meta charset="utf-8"><meta http-equiv="X-UA-Compatible" content="IE=edge">
    <style>
    :root{--accent:#5b4bd5;--bg:#f5f6fa;--user:#5b4bd5;--ai:#ffffff;--line:#e2e5ee;--muted:#6b7280}
    *{box-sizing:border-box}
    body{margin:0;padding:18px 22px 28px;background:var(--bg);font:14px/1.55 'Segoe UI',system-ui,sans-serif;color:#1f2330}
    .row{display:flex;margin:12px 0}.row.user{justify-content:flex-end}
    .bubble{max-width:88%;padding:10px 14px;border-radius:14px;box-shadow:0 1px 2px rgba(0,0,0,.06);overflow-wrap:anywhere}
    .user .bubble{background:var(--user);color:#fff;border-bottom-right-radius:4px;white-space:pre-wrap}
    .ai .bubble{background:var(--ai);border:1px solid var(--line);border-bottom-left-radius:4px}
    .err .bubble{background:#fff1f1;border-color:#f3b4b4;color:#8a1f1f}
    .meta{font-size:11px;color:var(--muted);margin-top:6px}
    .bubble p{margin:.35em 0}.bubble h1,.bubble h2,.bubble h3{margin:.8em 0 .3em;font-size:1.05em}
    .bubble pre{background:#0f1220;color:#e6e8f0;padding:10px 12px;border-radius:8px;overflow:auto;font:12px/1.45 Consolas,monospace}
    .bubble code{font:12.5px Consolas,monospace;background:#eef0f7;padding:1px 4px;border-radius:4px}
    .bubble pre code{background:none;padding:0;color:inherit}
    .bubble table{border-collapse:collapse;margin:.5em 0;font-size:13px}
    .bubble th,.bubble td{border:1px solid var(--line);padding:4px 8px;text-align:left;vertical-align:top}
    .bubble th{background:#f0f2f8}
    a{color:var(--accent);text-decoration:none}a:hover{text-decoration:underline}
    .user a{color:#fff}
    .tool{margin:8px 0 8px 0;max-width:88%}
    .tool details{background:#fff;border:1px solid var(--line);border-left:4px solid #1b9e77;border-radius:8px;padding:6px 12px}
    .tool details.bad{border-left-color:#d64545}
    .tool summary{cursor:pointer;font-size:13px;color:#2b3a55}
    .tool .q{background:#0f1220;color:#cfe3ff;padding:8px 10px;border-radius:6px;font:12px Consolas,monospace;white-space:pre-wrap;overflow-wrap:anywhere;margin:6px 0}
    .tool table{border-collapse:collapse;width:100%;font-size:12px;margin-top:6px}
    .tool td,.tool th{border-top:1px solid var(--line);padding:3px 6px;vertical-align:top;text-align:left}
    .tool td.snip{font:11.5px Consolas,monospace;color:#444;overflow-wrap:anywhere}
    .pill{display:inline-block;background:#eaf7f2;color:#0f6b50;border-radius:10px;padding:0 8px;font-size:11px;margin-left:4px}
    .pill.warn{background:#fff4dd;color:#8a5a00}
    .welcome{max-width:760px;margin:40px auto;text-align:center;color:#2b3350}
    .welcome h2{margin-bottom:4px}.welcome p{color:var(--muted)}
    .chips{display:flex;flex-direction:column;gap:8px;margin-top:18px;align-items:center}
    .chip{display:block;background:#fff;border:1px solid var(--line);border-radius:10px;padding:9px 14px;color:#2b3350;max-width:640px;text-align:left}
    .chip:hover{border-color:var(--accent);text-decoration:none;box-shadow:0 1px 4px rgba(91,75,213,.2)}
    #busy{display:none;margin:10px 0;max-width:88%;background:#fff;border:1px solid var(--line);border-left:4px solid var(--accent);border-radius:8px;padding:8px 14px}
    #busy.on{display:block}
    #busy .head{font-size:13px;color:#2b3350;display:flex;align-items:center;gap:8px}
    #busy .spin{width:12px;height:12px;border:2px solid #d8d4f5;border-top-color:var(--accent);border-radius:50%;animation:spin .8s linear infinite;flex:none}
    #busy ul{list-style:none;margin:6px 0 0;padding:0;font-size:12.5px}
    #busy li{display:flex;gap:8px;padding:2px 0;color:var(--muted)}
    #busy li .ic{width:14px;flex:none;color:#1b9e77;text-align:center}
    #busy li .tx{flex:1;overflow-wrap:anywhere}
    #busy li .du{flex:none;font-variant-numeric:tabular-nums}
    #busy li.cur{color:#1f2330;font-weight:600}
    #busy .hint{margin-top:6px;font-size:12px;color:#8a5a00;background:#fff4dd;border-radius:6px;padding:4px 8px}
    @keyframes spin{to{transform:rotate(360deg)}}
    </style></head><body>
    <div id="chat"></div><div id="busy"></div>
    <script>
    function setContent(html, stick){
      var near=(window.innerHeight+window.scrollY)>=document.body.scrollHeight-120;
      var open=[].slice.call(document.querySelectorAll('details[open]')).map(function(d){return d.id;});
      document.getElementById('chat').innerHTML=html;
      open.forEach(function(id){var d=document.getElementById(id); if(d) d.open=true;});
      if(stick||near) window.scrollTo(0,document.body.scrollHeight);
    }
    var live={start:0,steps:[],timer:0};
    function fmt(s){s=Math.max(0,s);return s<60?s.toFixed(0)+'s':Math.floor(s/60)+'m '+('0'+Math.floor(s%60)).slice(-2)+'s';}
    function esc(t){var d=document.createElement('div');d.textContent=t;return d.innerHTML;}
    function paintLive(){
      var b=document.getElementById('busy'),n=live.steps.length;
      if(!n){b.className='';b.innerHTML='';return;}
      var now=(Date.now()-live.start)/1000,h='<div class="head"><span class="spin"></span><span>Working \u00b7 <b>'+fmt(now)+'</b> elapsed</span></div><ul>';
      for(var i=0;i<n;i++){
        var st=live.steps[i],cur=i==n-1,end=cur?now:live.steps[i+1].s;
        h+='<li class="'+(cur?'cur':'')+'"><span class="ic">'+(cur?'\u25b6':'\u2713')+'</span><span class="tx">'+esc(st.t)+'</span><span class="du">'+fmt(end-st.s)+'</span></li>';
      }
      h+='</ul>';
      var last=live.steps[n-1];
      if(now-last.s>20)h+='<div class="hint">Still working on this step ('+fmt(now-last.s)+'). Large log sets and long answers can take a minute or two - you can press Stop at any time.</div>';
      b.innerHTML=h;b.className='on';
    }
    function setProgress(p){
      clearInterval(live.timer);
      if(!p||!p.steps.length){live.steps=[];paintLive();return;}
      live.start=Date.now()-p.elapsed*1000;live.steps=p.steps;
      paintLive();live.timer=setInterval(paintLive,1000);
      window.scrollTo(0,document.body.scrollHeight);
    }
    function pick(el){window.chrome.webview.postMessage(el.getAttribute('data-p'));return false;}
    </script></body></html>
    """;

    public static string Render(ChatSession? session)
    {
        if (session == null || session.Messages.Count == 0) return Welcome();

        var urls = BuildRefMap(session);
        var sb = new StringBuilder();
        foreach (var m in session.Messages)
        {
            switch (m.Role)
            {
                case ChatRole.User:
                    sb.Append("<div class='row user'><div class='bubble'>").Append(WebUtility.HtmlEncode(m.Text))
                      .Append("</div></div>");
                    break;
                case ChatRole.Assistant:
                    if (string.IsNullOrWhiteSpace(m.Text)) break;
                    var cls = m.IsError ? "ai err" : "ai";
                    sb.Append($"<div class='row {cls}'><div class='bubble'>");
                    sb.Append(m.IsError ? WebUtility.HtmlEncode(m.Text) : Markdown.ToHtml(LinkCitations(m.Text, urls), Pipeline));
                    if (!string.IsNullOrEmpty(m.Model))
                        sb.Append($"<div class='meta'>{WebUtility.HtmlEncode(m.Model)} · {m.Timestamp:HH:mm}</div>");
                    sb.Append("</div></div>");
                    break;
                case ChatRole.Tool:
                    if (m.Activity != null) AppendActivity(sb, m);
                    break;
            }
        }
        return sb.ToString();
    }

    private static void AppendActivity(StringBuilder sb, ChatMessage m)
    {
        var a = m.Activity!;
        var bad = a.Error != null;
        sb.Append("<div class='tool'>");
        sb.Append($"<details id='d{m.Id:N}' class='{(bad ? "bad" : "")}'><summary>🔎 <b>S{a.SearchNumber}</b> · Sumo Logic search");
        if (bad) sb.Append("<span class='pill warn'>failed</span>");
        else
        {
            var count = a.RecordCount > 0 ? $"{a.RecordCount:N0} records" : $"{a.MessageCount:N0} messages";
            sb.Append($"<span class='pill'>{count}</span>");
            if (a.Returned > 0 && (a.Truncated || a.Returned < Math.Max(a.MessageCount, a.RecordCount)))
                sb.Append($"<span class='pill warn'>{a.Returned:N0} read</span>");
            if (a.Partial) sb.Append("<span class='pill warn'>partial</span>");
        }
        sb.Append("</summary>");
        sb.Append($"<div class='q'>{WebUtility.HtmlEncode(a.Query)}</div>");
        sb.Append($"<div class='meta'>{WebUtility.HtmlEncode(a.From)} → {WebUtility.HtmlEncode(a.To)} · {a.DurationMs / 1000.0:0.0}s");
        if (!string.IsNullOrEmpty(a.Link)) sb.Append($" · <a href='{WebUtility.HtmlEncode(a.Link)}'>Open search in Sumo Logic ↗</a>");
        sb.Append("</div>");
        if (bad) sb.Append($"<div class='meta' style='color:#a33'>{WebUtility.HtmlEncode(a.Error!)}</div>");

        if (a.References.Count > 0)
        {
            sb.Append("<table><tr><th>Ref</th><th>Time (UTC)</th><th>Source</th><th>Message</th></tr>");
            foreach (var r in a.References)
            {
                sb.Append("<tr>")
                  .Append($"<td><a href='{WebUtility.HtmlEncode(r.Url)}'>{r.Ref}</a></td>")
                  .Append($"<td>{WebUtility.HtmlEncode(r.Time)}</td>")
                  .Append($"<td>{WebUtility.HtmlEncode(r.Source)}</td>")
                  .Append($"<td class='snip'>{WebUtility.HtmlEncode(r.Snippet)}</td></tr>");
            }
            sb.Append("</table>");
        }
        sb.Append("</details></div>");
    }

    public static Dictionary<string, string> BuildRefMap(ChatSession session)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in session.Messages)
        {
            var a = m.Activity;
            if (a == null) continue;
            if (!string.IsNullOrEmpty(a.Link)) map[$"S{a.SearchNumber}"] = a.Link;
            foreach (var r in a.References) map[r.Ref] = r.Url;
        }
        return map;
    }

    /// <summary>Turns citations like [S1-3] or [S1-3, S1-4] into links that open the exact search in Sumo Logic.</summary>
    public static string LinkCitations(string text, Dictionary<string, string> urls)
        => Citation.Replace(text, m =>
        {
            var tokens = m.Groups[1].Value.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return string.Join(" ", tokens.Select(t =>
                urls.TryGetValue(t, out var url) ? $"\\[[{t}]({url})\\]" : $"\\[{t}\\]"));
        });

    private static string Welcome()
    {
        string Chip(string text) =>
            $"<a href='#' class='chip' data-p=\"{WebUtility.HtmlEncode(text)}\" onclick='return pick(this)'>{WebUtility.HtmlEncode(text)}</a>";

        return "<div class='welcome'><h2>Ask your logs anything</h2>" +
               "<p>I search Sumo Logic for you, read the results, and explain what happened - with links back to the exact searches.</p>" +
               "<div class='chips'>" +
               Chip("Scan for log \"0d16dea0-e17c-4caa-a623-e099ab51c943\" in the last 30 days and tell me what is happening there") +
               Chip("Which source categories logged the most errors in the last 24 hours, and what are the top error messages?") +
               Chip("Show a timeline of warnings and errors for the last 6 hours grouped by hour") +
               "</div></div>";
    }

    public static string ToMarkdown(ChatSession session)
    {
        var urls = BuildRefMap(session);
        var sb = new StringBuilder();
        sb.AppendLine($"# {session.Title}").AppendLine().AppendLine($"_Exported {DateTimeOffset.Now:yyyy-MM-dd HH:mm}_").AppendLine();
        foreach (var m in session.Messages)
        {
            if (m.Role == ChatRole.User) sb.AppendLine("## 🧑 You").AppendLine().AppendLine(m.Text).AppendLine();
            else if (m.Role == ChatRole.Assistant && !string.IsNullOrWhiteSpace(m.Text))
                sb.AppendLine("## 🤖 Assistant").AppendLine().AppendLine(LinkCitations(m.Text, urls)).AppendLine();
        }
        var searches = session.Messages.Where(m => m.Activity != null).Select(m => m.Activity!).ToList();
        if (searches.Count > 0)
        {
            sb.AppendLine("## Sumo Logic searches").AppendLine();
            foreach (var a in searches)
                sb.AppendLine($"- **S{a.SearchNumber}** `{a.Query}` ({a.From} → {a.To}) - {a.MessageCount:N0} messages" +
                              (a.Link != null ? $" - [open in Sumo Logic]({a.Link})" : ""));
        }
        return sb.ToString();
    }
}
