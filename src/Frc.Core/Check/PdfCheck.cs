using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace HackNyang.Frc.Check;
/// <summary>
/// PDF 검사. 파일 첫 바이트부터 끝까지 빈틈없이 읽어, 모든 조각이 PDF 문법에 맞고 압축된 내용의 확인 값이 맞고
/// 목차(xref)가 실제 자리와 맞는지 본다. 확인할 방법이 없는 내용이 섞여 있으면 "확인 못 함"으로 둔다.
/// </summary>
public static class PdfCheck
{
    const string Tool = "복구냥 PDF 검사";
    sealed class Bad(string m, int at) : Exception(m)
    {
        public int At { get; } = at;
    }

    sealed class Heavy() : Exception("너무 복잡합니다.");
    /// <summary>한 번의 검사에서 쓰는 힘의 한도. 작은 PDF로도 끝없이 일을 시킬 수 있어 문서 전체에서 함께 센다.</summary>
    sealed class Work(CancellationToken cancel)
    {
        int _left = 10_000_000;
        /// <summary>확인 값이 없는 사진(JPEG)이 든 문서인지. 그러면 통과해도 "확인 값이 맞았다"고 하지 않는다.</summary>
        public bool Photo;
        public CancellationToken Cancel => cancel;

        public void Spend()
        {
            if (--_left < 0)
                throw new Heavy();
            if ((_left & 0xFFF) == 0)
                cancel.ThrowIfCancellationRequested();
        }
    }

    enum K
    {
        Null,
        Bool,
        Int,
        Real,
        Name,
        Str,
        Arr,
        Dict,
        Ref
    }

    sealed record V(K Kind, long Num = 0, string? Text = null, List<V>? Items = null, Dictionary<string, V>? Map = null)
    {
        public V? this[string k] => Map is not null && Map.TryGetValue(k, out var v) ? v : null;
        public bool Is(string name) => Kind == K.Name && Text == name;
    }

    static readonly V Nothing = new(K.Null);
    sealed class Lexer(byte[] d, int at, int end, Work work)
    {
        public int At = at;
        int _depth;
        public static bool Space(byte b) => b is 0 or 9 or 10 or 12 or 13 or 32;
        static bool Delim(byte b) => b is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';
        public void Skip()
        {
            while (At < end)
            {
                byte b = d[At];
                if (Space(b))
                    At++;
                else if (b == '%')
                {
                    while (At < end && d[At] is not (10 or 13))
                        At++;
                }
                else
                    break;
            }
        }

        public bool End
        {
            get
            {
                Skip();
                return At >= end;
            }
        }

        public string Word()
        {
            Skip();
            int s = At;
            while (At < end && !Space(d[At]) && !Delim(d[At]) && At - s < 64)
                At++;
            return Encoding.Latin1.GetString(d, s, At - s);
        }

        public bool Eat(string w)
        {
            Skip();
            if (At + w.Length > end || !d.AsSpan(At, w.Length).SequenceEqual(Encoding.Latin1.GetBytes(w)))
                return false;
            At += w.Length;
            return true;
        }

        public bool Int(out long v)
        {
            Skip();
            int s = At;
            v = 0;
            while (At < end && d[At] is >= (byte)'0' and <= (byte)'9' && At - s < 18)
                v = v * 10 + d[At++] - '0';
            return At > s;
        }

        public V Value()
        {
            Skip();
            if (At >= end)
                throw new Bad("도중에 끊겼습니다.", At);
            work.Spend();
            if (_depth > 100)
                throw new Bad("묶음이 너무 깊습니다.", At);
            byte b = d[At];
            int s = At;
            if (b == '/')
            {
                At++;
                return new V(K.Name, Text: Name());
            }

            if (b == '(')
                return String();
            if (b == '<')
            {
                if (At + 1 < end && d[At + 1] == '<')
                    return Dict();
                At++;
                while (At < end && d[At] != '>')
                {
                    if (!Space(d[At]) && !Uri.IsHexDigit((char)d[At]))
                        throw new Bad("글자 표기가 잘못됐습니다.", At);
                    At++;
                }

                if (At++ >= end)
                    throw new Bad("도중에 끊겼습니다.", At);
                return new V(K.Str);
            }

            if (b == '[')
            {
                At++;
                _depth++;
                var l = new List<V>();
                for (; ; )
                {
                    Skip();
                    if (At < end && d[At] == ']')
                    {
                        At++;
                        _depth--;
                        return new V(K.Arr, Items: l);
                    }

                    l.Add(Value());
                }
            }

            if (b is (byte)'+' or (byte)'-' or (byte)'.' or (>= (byte)'0' and <= (byte)'9'))
            {
                string w = Word();
                if (w.Length == 0 || !w.All(c => c is '+' or '-' or '.' or (>= '0' and <= '9')))
                    throw new Bad("숫자가 잘못됐습니다.", s);
                if (w[0] is '+' or '-' && w.Length > 1 && w[1..].All(char.IsAsciiDigit))
                    return long.TryParse(w, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long signed) ? new V(K.Int, signed) : new V(K.Real);
                if (!w.All(char.IsAsciiDigit))
                    return new V(K.Real);
                if (!long.TryParse(w, NumberStyles.None, CultureInfo.InvariantCulture, out long n))
                    return new V(K.Real);
                int back = At;
                if (Int(out _) && At < end && Space(d[At]) && Eat("R") && (At >= end || Space(d[At]) || Delim(d[At])))
                    return new V(K.Ref, n);
                At = back;
                return new V(K.Int, n);
            }

            return Word() switch
            {
                "true" => new V(K.Bool, 1),
                "false" => new V(K.Bool),
                "null" => Nothing,
                _ => throw new Bad("PDF에 없는 낱말이 있습니다.", s)
            };
        }

        string Name()
        {
            int s = At;
            while (At < end && !Space(d[At]) && !Delim(d[At]))
            {
                if (d[At] < 33)
                    throw new Bad("이름이 잘못됐습니다.", At);
                At++;
            }

            if (At - s > 1024)
                throw new Bad("이름이 너무 깁니다.", s);
            return Encoding.Latin1.GetString(d, s, At - s);
        }

        V String()
        {
            int deep = 0, s = At;
            for (; At < end; At++)
            {
                byte b = d[At];
                if (b == '\\')
                    At++;
                else if (b == '(')
                    deep++;
                else if (b == ')' && --deep == 0)
                {
                    At++;
                    return new V(K.Str);
                }

                if (At - s > 16 << 20)
                    break;
            }

            throw new Bad("글자가 끝나지 않습니다.", s);
        }

        V Dict()
        {
            At += 2;
            _depth++;
            var m = new Dictionary<string, V>();
            for (; ; )
            {
                Skip();
                if (At + 1 < end && d[At] == '>' && d[At + 1] == '>')
                {
                    At += 2;
                    _depth--;
                    return new V(K.Dict, Map: m);
                }

                if (At >= end || d[At] != '/')
                    throw new Bad("묶음 안의 이름이 잘못됐습니다.", At);
                At++;
                string n = Name();
                m[n] = Value();
            }
        }
    }

    sealed record Obj(int At, V Value, int DataAt, int DataLen);
    public static CheckResult Run(byte[] d, CancellationToken cancel)
    {
        try
        {
            return Run(d, new Work(cancel));
        }
        catch (Heavy)
        {
            return CheckResult.CannotCheck(Tool, "지나치게 복잡하게 만든 문서라 끝까지 검사하지 않았습니다.");
        }
    }

    static CheckResult Run(byte[] d, Work work)
    {
        if (d.Length < 32 || !d.AsSpan(0, 5).SequenceEqual("%PDF-"u8))
            return CheckResult.Broken(Tool, "PDF 문서가 아닙니다.");
        var objs = new Dictionary<long, List<Obj>>();
        var tables = new List<(long Num, long At)>();
        var trailers = new List<V>();
        var starts = new List<long>();
        var xrefs = new HashSet<long>();
        int lastEof = -1;
        try
        {
            var x = new Lexer(d, 0, d.Length, work);
            while (!x.End)
            {
                work.Cancel.ThrowIfCancellationRequested();
                int s = x.At;
                if (x.Eat("xref"))
                {
                    xrefs.Add(s);
                    Table(x, tables, d, work);
                    continue;
                }

                if (x.Eat("trailer"))
                {
                    trailers.Add(x.Value());
                    continue;
                }

                if (x.Eat("startxref"))
                {
                    if (!x.Int(out long v))
                        throw new Bad("목차 자리가 없습니다.", s);
                    starts.Add(v);
                    int p = x.At;
                    while (p < d.Length && Lexer.Space(d[p]))
                        p++;
                    if (p + 5 <= d.Length && d.AsSpan(p, 5).SequenceEqual("%%EOF"u8))
                        lastEof = p + 5;
                    continue;
                }

                if (!x.Int(out long num) || !x.Int(out _) || !x.Eat("obj"))
                    throw new Bad("조각이 시작돼야 할 자리에 다른 내용이 있습니다.", s);
                x.Skip();
                V val = x.At + 6 <= d.Length && d.AsSpan(x.At, 6).SequenceEqual("endobj"u8) ? Nothing : x.Value();
                int at = 0, len = -1;
                if (val.Kind == K.Dict && x.Eat("stream"))
                {
                    at = x.At;
                    if (at < d.Length && d[at] == 13)
                        at++;
                    if (at < d.Length && d[at] == 10)
                        at++;
                    if (val["Length"] is { Kind: K.Int } l)
                    {
                        if (l.Num > d.Length - at)
                            throw new Bad("내용이 도중에 끊겼습니다.", s);
                        len = (int)l.Num;
                    }
                    else
                    {
                        int e = d.AsSpan(at).IndexOf("endstream"u8);
                        if (e < 0)
                            throw new Bad("내용이 끝나지 않습니다.", s);
                        len = e;
                        if (len > 0 && d[at + len - 1] == 10)
                            len--;
                        if (len > 0 && d[at + len - 1] == 13)
                            len--;
                    }

                    x.At = at + len;
                    int gap = x.At;
                    while (gap < d.Length && Lexer.Space(d[gap]))
                        gap++;
                    if (gap - x.At > 4)
                        throw new Bad("내용의 길이가 맞지 않습니다.", x.At);
                    x.At = gap;
                    if (!x.Eat("endstream"))
                        throw new Bad("내용의 길이가 맞지 않습니다.", at);
                }

                if (!x.Eat("endobj"))
                    throw new Bad("조각이 끝나지 않습니다.", x.At);
                if (!objs.TryGetValue(num, out var list))
                    objs[num] = list = [];
                list.Add(new Obj(s, val, at, len));
                if (val["Type"]?.Is("XRef") == true)
                {
                    xrefs.Add(s);
                    trailers.Add(val);
                }
            }
        }
        catch (Bad e)
        {
            return CheckResult.Damaged(Tool, $"{PngCheck.Percent(e.At, d.Length)} 지점에서 오류가 발견됐습니다. 그 부분이 다른 내용으로 바뀌었거나 잘렸습니다.") with
            {
                Raw = $"{e.Message} (바이트 {e.At})"
            };
        }

        if (objs.Count == 0)
            return CheckResult.Broken(Tool, "문서 내용이 없습니다.");
        if (starts.Count == 0 || lastEof < 0)
            return CheckResult.Damaged(Tool, "문서의 끝부분이 없습니다. 뒷부분이 잘렸습니다.");
        if (d.AsSpan(lastEof).IndexOfAnyExcept("\0\t\n\f\r "u8) >= 0)
            return CheckResult.Damaged(Tool, "문서의 끝 표시 뒤에 맞지 않는 내용이 있습니다.");
        if (trailers.Any(t => t["Encrypt"] is not null))
            return CheckResult.CannotCheck(Tool, "암호나 권한 제한이 걸린 문서라 내용을 검사할 수 없습니다. 구조는 맞습니다.");
        long blind = 0;
        string? blindWhy = null;
        var inner = new Dictionary<long, V>();
        bool looseXref = false;
        foreach (var o in objs.Values.SelectMany(l => l).Where(o => o.DataLen > 0))
        {
            work.Cancel.ThrowIfCancellationRequested();
            var r = Stream(d, o, work, out byte[]? plain, out string? why);
            if (r == false)
                return CheckResult.Damaged(Tool, $"{PngCheck.Percent(o.DataAt, d.Length)} 지점의 내용이 깨졌습니다.") with
                {
                    Raw = $"{why} (바이트 {o.DataAt})"
                };
            if (r is null)
            {
                blind += o.DataLen;
                blindWhy ??= why;
            }

            if (plain is null)
                continue;
            if (o.Value["Type"]?.Is("ObjStm") == true && !Inner(plain, o.Value, inner, work, ref looseXref))
                return CheckResult.Damaged(Tool, "묶어 둔 조각을 읽을 수 없습니다.");
            if (o.Value["Type"]?.Is("XRef") == true && !XrefStream(plain, o.Value, tables, work))
                return CheckResult.Damaged(Tool, "문서의 목차를 읽을 수 없습니다.");
        }

        foreach (var (num, at) in tables)
            if (!objs.TryGetValue(num, out var l) || l.All(o => o.At != at))
                looseXref = true;
        if (starts.Any(s => s != 0 && !xrefs.Contains(s)))
            looseXref = true;
        V? Find(V? v) => v?.Kind != K.Ref ? v : objs.TryGetValue(v.Num, out var l) ? l[^1].Value : inner.GetValueOrDefault(v.Num);
        var root = Find(trailers.LastOrDefault(t => t["Root"] is not null)?["Root"]);
        var pages = Find(root?["Pages"]);
        if (root is null || root["Type"]?.Is("Catalog") != true || pages is null)
            return CheckResult.Damaged(Tool, "문서의 첫 묶음이나 쪽 목록이 없습니다.");
        long count = Find(pages["Count"])?.Num ?? 0;
        var info = new MediaInfo(Codec: count > 0 ? $"{Text.Count(count)}쪽" : null);
        if (looseXref)
            return CheckResult.Unsure(Tool, "조각은 모두 읽히지만 목차가 실제 자리와 맞지 않습니다.", info);
        if (blind > 0)
            return CheckResult.Unsure(Tool, $"읽을 수 있는 부분에는 오류가 없지만, 확인할 방법이 없는 내용이 {Text.Size(blind)} 있습니다.", info) with
            {
                Raw = blindWhy
            };
        var previous = trailers.Where(t => t["Prev"] is not null).Select(t => t["Prev"]).ToList();
        if (previous.Any(p => p is not { Kind: K.Int } || !xrefs.Contains(p.Num)) ||
            starts.Count > 1 && (previous.Count < starts.Count - 1 ||
              !starts.Take(starts.Count - 1).SequenceEqual(previous.Select(p => p!.Num))))
            return CheckResult.Unsure(Tool, "이전 판을 가리키는 연결을 확인할 수 없습니다. 열리는 이전 판일 수 있어요.", info);
        return CheckResult.Pass(Tool, !work.Photo, info) with
        {
            Reason = $"문서 끝 표시까지 {lastEof:N0}바이트를 확인했습니다. 뒤쪽 공백·줄바꿈 {d.Length-lastEof}바이트가 원래 파일에 속했는지는 알 수 없습니다. 목차 {starts.Count}개를 읽었지만 열리는 이전 판일 수 있어요."
        };
    }

    static void Table(Lexer x, List<(long, long)> into, byte[] d, Work work)
    {
        for (; ; )
        {
            x.Skip();
            int s = x.At;
            if (!x.Int(out long first))
            {
                return;
            }

            if (!x.Int(out long n) || n > 10_000_000)
                throw new Bad("목차가 잘못됐습니다.", s);
            for (long i = 0; i < n; i++)
            {
                work.Spend();
                if (!x.Int(out long at) || !x.Int(out _))
                    throw new Bad("목차가 잘못됐습니다.", x.At);
                x.Skip();
                if (x.At >= d.Length || d[x.At] is not ((byte)'n' or (byte)'f'))
                    throw new Bad("목차가 잘못됐습니다.", x.At);
                if (d[x.At++] == 'n' && at > 0)
                    into.Add((first + i, at));
            }
        }
    }

    /// <summary>true는 확인됨, false는 깨짐, null은 확인할 방법이 없음.</summary>
    static bool? Stream(byte[] d, Obj o, Work work, out byte[]? plain, out string? why)
    {
        plain = null;
        why = null;
        var f = o.Value["Filter"];
        var names = f is null ? [] : f.Kind == K.Name ? [f.Text!] : f.Items?.Select(i => i.Text ?? "?").ToList() ?? [];
        bool special = o.Value["Type"] is { } t && (t.Is("ObjStm") || t.Is("XRef"));
        var data = d.AsSpan(o.DataAt, o.DataLen);
        if (names.Count == 0)
        {
            if (special)
            {
                plain = data.ToArray();
                return true;
            }

            if (o.Value["Type"]?.Is("Metadata") == true)
            {
                var xml = data.TrimEnd("\0\t\n\r "u8);
                if (ZipCheck.Xml(xml.ToArray()))
                    return true;
                why = "문서 정보 XML이 깨짐";
                return false;
            }

            why = "압축하지 않은 내용";
            return null;
        }

        if (names[0] is "DCTDecode" or "DCT")
        {
            work.Photo = true;
            return Jpeg(data.ToArray(), names.Count == 1, work, out why);
        }

        if (names[0] is not ("FlateDecode" or "Fl"))
        {
            why = names[0];
            return null;
        }

        if (data.Length < 2 || (data[0] & 15) != 8 || (data[0] << 8 | data[1]) % 31 != 0)
        {
            why = "압축의 시작이 잘못됨";
            return false;
        }

        bool need = special || names.Count > 1;
        var m = need ? new MemoryStream() : null;
        var adler = new Adler32();
        var src = new ByteSource(d, o.DataAt + 2, o.DataAt + o.DataLen);
        var z = new Inflater(src, b =>
        {
            work.Cancel.ThrowIfCancellationRequested();
            adler.Add(b);
            m?.Write(b);
        }, need ? 256 << 20 : 4L << 30);
        var e = z.Run();
        if (e == InflateEnd.TooBig)
        {
            why = "풀면 지나치게 커지는 내용";
            return null;
        }

        if (e != InflateEnd.Ok)
        {
            why = $"압축 풀기 {e}";
            return false;
        }

        Span<byte> tail = stackalloc byte[4];
        bool? ok = true;
        if (!src.Read(tail))
        {
            why = "확인 값이 없는 압축";
            ok = null;
        }
        else if (BinaryPrimitives.ReadUInt32BigEndian(tail) != adler.Value)
        {
            why = "확인 값이 다름";
            return false;
        }
        else if (src.Remaining > 2)
        {
            why = "압축 뒤에 남은 내용";
            return false;
        }

        if (special)
            plain = m!.ToArray();
        else if (names.Count > 1 && names[1] is "DCTDecode" or "DCT")
        {
            if (Jpeg(m!.ToArray(), names.Count == 2, work, out why) == false)
                return false;
        }

        return ok;
    }

    static bool? Jpeg(byte[] j, bool only, Work work, out string? why)
    {
        why = null;
        if (!only)
        {
            why = "겹쳐 쓴 압축";
            return null;
        }

        var r = JpegCheck.Run(j, work.Cancel);
        why = r.Raw ?? r.Reason;
        return r.State switch
        {
            Store.CheckState.FullPassed => true,
            Store.CheckState.PartlyDamaged or Store.CheckState.CannotOpen => false,
            _ => null
        };
    }

    /// <summary>묶어 둔 조각들을 푼다. 조각은 다음 조각이 시작되는 자리까지만 읽는다. 같은 자리를 여러 번 가리키게 만들면 작은 파일로 엄청난 양을 읽게 할 수 있어 한 번만 읽고 표시해 둔다.</summary>
    static bool Inner(byte[] p, V dict, Dictionary<long, V> into, Work work, ref bool odd)
    {
        long n = dict["N"]?.Num ?? 0, first = dict["First"]?.Num ?? 0;
        if (n < 0 || n > 1_000_000 || first < 0 || first > p.Length)
            return false;
        try
        {
            var h = new Lexer(p, 0, (int)first, work);
            var list = new List<(int At, long Num)>();
            for (int i = 0; i < n; i++)
            {
                work.Spend();
                if (!h.Int(out long num) || !h.Int(out long at) || first + at >= p.Length)
                    return false;
                list.Add(((int)(first + at), num));
            }

            list.Sort();
            for (int i = 0; i < list.Count; i++)
                if (i > 0 && list[i].At == list[i - 1].At)
                {
                    odd = true;
                    into[list[i].Num] = into[list[i - 1].Num];
                }
                else
                {
                    int next = i + 1;
                    while (next < list.Count && list[next].At == list[i].At)
                        next++;
                    into[list[i].Num] = new Lexer(p, list[i].At, next < list.Count ? list[next].At : p.Length, work).Value();
                }

            return true;
        }
        catch (Bad)
        {
            return false;
        }
    }

    static bool XrefStream(byte[] p, V dict, List<(long, long)> into, Work work)
    {
        var w = dict["W"]?.Items?.Select(v => (int)Math.Clamp(v.Num, 0, 8)).ToArray();
        if (w is not { Length: 3 })
            return false;
        int row = w.Sum();
        if (row == 0)
            return false;
        var parms = dict["DecodeParms"];
        if (parms?.Kind == K.Arr)
            parms = parms.Items!.FirstOrDefault();
        long pred = parms?["Predictor"]?.Num ?? 1;
        if (pred >= 10)
        {
            int col = (int)Math.Clamp(parms!["Columns"]?.Num ?? 1, 1, 4096);
            if (p.Length % (col + 1) != 0)
                return false;
            int rows = p.Length / (col + 1);
            var q = new byte[rows * col];
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < col; c++)
                {
                    int v = p[r * (col + 1) + 1 + c], a = c > 0 ? q[r * col + c - 1] : 0, b = r > 0 ? q[(r - 1) * col + c] : 0, g = r > 0 && c > 0 ? q[(r - 1) * col + c - 1] : 0;
                    int f = p[r * (col + 1)];
                    if (f > 4)
                        return false;
                    int pa = Math.Abs(b - g), pb = Math.Abs(a - g), pc = Math.Abs(a + b - 2 * g);
                    q[r * col + c] = (byte)(v + f switch
                    {
                        0 => 0,
                        1 => a,
                        2 => b,
                        3 => (a + b) / 2,
                        _ => pa <= pb && pa <= pc ? a : pb <= pc ? b : g
                    });
                }

            p = q;
        }
        else if (pred != 1)
            return false;
        var idx = dict["Index"]?.Items?.Select(v => v.Num).ToList() ?? [0, dict["Size"]?.Num ?? 0];
        int at = 0;
        for (int i = 0; i + 1 < idx.Count; i += 2)
            for (long k = 0; k < idx[i + 1]; k++)
            {
                work.Spend();
                if (at + row > p.Length)
                    return false;
                long Field(int s, int n)
                {
                    long v = 0;
                    for (int j = 0; j < n; j++)
                        v = v << 8 | p[s + j];
                    return v;
                }

                long type = w[0] == 0 ? 1 : Field(at, w[0]);
                if (type == 1)
                    into.Add((idx[i] + k, Field(at + w[0], w[1])));
                at += row;
            }

        return true;
    }
}
