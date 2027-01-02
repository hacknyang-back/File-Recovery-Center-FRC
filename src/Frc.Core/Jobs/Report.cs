using System.Globalization;
using System.Net;
using System.Text;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Jobs;
/// <summary>저장 폴더에 남기는 작업 보고서. 파일 이름은 믿을 수 없는 글자이므로 모두 글자로만 보이게 바꿔 적고, 스크립트는 넣지 않는다.</summary>
public static class JobReport
{
    const int MaxRows = 5000;
    static string H(string? s) => WebUtility.HtmlEncode(SafeText(s ?? ""));
    /// <summary>글자 방향을 뒤집는 글자와 제어 글자를 눈에 보이는 네모로 바꾼다.</summary>
    public static string SafeText(string s) => string.Concat(s.Select(c => char.IsControl(c) || c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069' or '\u200E' or '\u200F' or '\u061C' ? '□' : c));
    /// <summary>글 미리보기처럼 줄바꿈은 남겨야 할 때 쓴다.</summary>
    public static string SafeLines(string s) => string.Join("\n", s.ReplaceLineEndings("\n").Split('\n').Select(l => SafeText(l.Replace("\t", "    "))));
    public static (string Html, string Csv) Write(SafeRoot root, JobPlan plan, JobStore store, SaveResult r, DateTime now, bool expert)
    {
        string stamp = now.ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture);
        string html = Html(plan, store, r, now, expert), csv = Csv(r);
        var made = new List<string>();
        string Put(string name, string text)
        {
            var (s, rel) = root.CreateUnique(name);
            string full = Path.Combine(root.Path, rel);
            made.Add(full);
            using (s)
            {
                s.Write(Encoding.UTF8.GetPreamble());
                s.Write(Encoding.UTF8.GetBytes(text));
            }

            return full;
        }

        try
        {
            return (Put($"복구 보고서 {stamp}.html", html), Put($"복구 목록 {stamp}.csv", csv));
        }
        catch
        {
            // 둘 다 쓰지 못했으면 반쪽을 남기지 않는다. 남기면 다시 만들 때 "(2)" 사본이 생긴다. 방금 새로 만든 파일만 지운다.
            foreach (var f in made)
                try
                {
                    File.Delete(f);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }

            throw;
        }
    }

    // Allowlist only counts and fixed text. Do not interpolate message, engine output, paths or names.
    public static string Share(SaveResult result) =>
        $"복구냥 {Product.Version} · 공유용 요약\r\n{result.Totals}\r\n" +
        $"직접 확인할 사본 {result.Items.Count(i => i.Relative is not null && (!i.Complete || i.State != Shown.Passed || i.PhotoOnly)):N0}개\r\n" +
        "사본 확인은 저장한 바이트의 확인입니다. 지우기 전과 같은지, 최신 판인지는 보장하지 않습니다.";

    internal static string Csv(SaveResult r)
    {
        // 표 계산 프로그램이 수식으로 읽는 첫 글자는 앞에 작은따옴표를 붙인다.
        static string C(string? s)
        {
            s = SafeText(s ?? "");
            if (s.Length > 0 && "=+-@\t\r".Contains(s[0]))
                s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        var b = new StringBuilder("상태,원래 이름,원래 위치,크기(바이트),저장한 이름,SHA-256,설명,찾은 방법,시작 바이트,사본 대조\r\n");
        foreach (var i in r.Items)
            b.Append(string.Join(',', C(i.Relative is null ? i.SameAs is null ? "저장하지 못함" : "건너뜀" : i.DisplayLabel), C(i.Name), C(i.Folder), i.Size.ToString(CultureInfo.InvariantCulture), C(i.Relative), C(i.Sha256), C(i.Problem ?? (i.SameAs is { } s ? "내용이 같은 파일을 이미 저장했습니다: " + s : i.Reason)), C(i.Source), i.Offset < 0 ? "" : i.Offset.ToString(CultureInfo.InvariantCulture), C(i.Relative is null ? "" : i.Complete ? "일치" : "일부 또는 변경"))).Append("\r\n");
        return b.ToString();
    }

    internal static string Html(JobPlan p, JobStore store, SaveResult r, DateTime now, bool expert)
    {
        var b = new StringBuilder();
        void Row(string k, string? v)
        {
            if (!string.IsNullOrEmpty(v))
                b.Append("<tr><th>").Append(H(k)).Append("</th><td>").Append(H(v)).Append("</td></tr>");
        }

        b.Append("""
            <!doctype html><html lang="ko"><head><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'"><title>복구냥 작업 보고서</title><style>
            body{font:15px/1.6 'Malgun Gothic',sans-serif;max-width:1000px;margin:32px auto;padding:0 20px;color:#1d2b30;background:#fff}h1{font-size:24px}h2{font-size:18px;margin-top:32px}
            table{border-collapse:collapse;width:100%}th,td{border-bottom:1px solid #d9e0e2;padding:6px 8px;text-align:left;vertical-align:top;word-break:break-all}th{white-space:nowrap}.note{background:#f2f5f6;padding:12px 16px;border-left:4px solid #17786c}.mono{font:12px Consolas,monospace}
            </style></head><body><h1>복구냥 작업 보고서</h1>
            """);
        b.Append("<table>");
        Row("저장 결과", r.Totals);
        Row("직접 확인", "일부만 읽혔거나 내용 확인이 필요한 사본은 아래 목록에서 설명을 확인하세요.");
        Row("만든 때", now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        Row("프로그램", "복구냥 " + Product.Version);
        Row("원본", $"{p.SourceName} ({Text.Size(p.SourceLength)})");
        Row("상황", Situations.Label(p.Situation));
        Row("방식", p.Method == Method.Preserve ? "원본 보존 복구 (복사본을 만들고 복사본에서 찾음)" : p.ImagePath is not null ? "이미지 파일에서 바로 찾음" : "일반 복구 (장치를 바로 읽음)");
        Row("원본을 연 방법", "읽기 전용으로 열었습니다. Windows가 장치를 연결하면서 스스로 바꾼 내용까지 막은 것은 아닙니다.");
        Row("이미지 SHA-256", store.Get("input_sha256"));
        Row("복사본 SHA-256", store.Get("image_sha256"));
        Row("읽지 못한 곳", store.Get("image_bad"));
        Row("다 보지 못한 정밀 검색", store.Get("deep_end") == "Running" ? "정밀 검색이 끝나지 않은 때에 만든 보고서입니다." : RecoveryJob.Unseen(store));
        Row("저장한 곳", r.Folder);
        Row("걸린 시간", Text.Took(r.Took));
        b.Append("</table>");
        b.Append($"<h2>결과</h2><p>검사 통과 {r.Saved(Shown.Passed)}개, {(r.PhotosOnly > 0 ? $"사진만 판독 {r.PhotosOnly}개, " : "")}손상 의심 {r.Saved(Shown.Suspect)}개, 확인 못 함 {r.Saved(Shown.Unknown)}개를 저장했습니다. 저장하지 못한 파일은 {r.Failed}개입니다.{(r.Skipped > 0 ? $" 내용이 같아 건너뛴 파일은 {r.Skipped}개입니다." : "")}</p>{(r.Message is null ? "" : $"<p>{H(r.Message)}</p>")}{(r.UnmarkedNote is { } u ? $"<p>{H(u)}</p>" : "")}");
        b.Append("<p class=note>\"검사 통과\"는 검사에서 문제를 찾지 못했다는 뜻이며, 지워지기 전과 완전히 같다는 보장은 아닙니다. 중요한 파일은 직접 열어 확인해 주세요.</p>");
        b.Append("<h2>파일</h2><table><tr><th>상태</th><th>저장한 이름</th><th>원래 위치</th><th>크기</th><th>설명</th></tr>");
        foreach (var i in r.Items.Take(MaxRows))
            b.Append($"<tr><td>{H(i.Relative is null ? i.SameAs is null ? "저장하지 못함" : "건너뜀" : i.DisplayLabel)}</td><td>{H(i.Relative ?? i.Name)}{(expert && i.Sha256 is not null ? $"<div class=mono>{H(i.Sha256)}</div>" : "")}</td><td>{H(i.Folder.Length == 0 ? "/" : i.Folder)}</td><td>{H(Text.Size(i.Size))}</td><td>{H(i.Problem ?? (i.SameAs is { } s ? "내용이 같은 파일을 이미 저장했습니다: " + s : i.Reason))}</td></tr>");
        b.Append("</table>");
        if (r.Items.Count > MaxRows)
            b.Append($"<p>여기에는 {Text.Count(MaxRows)}개까지만 적었습니다. 전체 목록은 함께 저장한 CSV 파일에 있습니다.</p>");
        if (expert)
        {
            b.Append("<h2>검색 프로그램</h2><table>");
            foreach (var e in EngineCatalog.Manifest.Packages)
                Row(e.Name, $"{e.Version} (묶음 SHA-256 {e.PackageSha256})");
            b.Append("</table><h2>작업 기록</h2><table>");
            // 엔진의 원문 기록에는 컴퓨터 이름이나 폴더 경로가 들어 있을 수 있어 종류와 시각만 적는다.
            foreach (var (at, kind, _) in store.Events().TakeLast(200))
                Row(at.ToString("HH:mm:ss", CultureInfo.InvariantCulture), kind);
            b.Append("</table>");
        }

        return b.Append("<p>다음을 위해: 중요한 파일은 두 군데 이상에 보관해 두세요.</p></body></html>").ToString();
    }
}
