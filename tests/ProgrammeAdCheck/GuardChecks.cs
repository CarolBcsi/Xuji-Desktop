using System.Security.Cryptography;
using System.Text.Json;
using Xuji.Core;

internal static partial class Program
{
    sealed class Unreadable : IProgrammeAdOcr
    {
        public ProgrammeAdLine[] Read(byte[] sample, int w, int h, CancellationToken ct) =>
            throw new InvalidDataException("synthetic raw ocr private text https://never.invalid/trap");
        public void Dispose() { }
    }

    sealed class WaitForCancel : IProgrammeAdOcr
    {
        public ProgrammeAdLine[] Read(byte[] sample, int w, int h, CancellationToken ct)
        {
            if (!ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(8))) throw new Exception("no timeout");
            ct.ThrowIfCancellationRequested();
            return [];
        }
        public void Dispose() { }
    }

    static async Task GuardChecks(string dir, (string File, MediaInfo Info) clip)
    {
        var hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(clip.File)));
        Task<ProgrammeAdReport> With(Func<IProgrammeAdOcr> create, CancellationToken ct = default,
            int budgetMs = 5000) => ProgrammeAd.ScanCoreAsync(clip.File, FFmpeg, clip.Info, ct, hash,
                null, create, TimeSpan.FromMilliseconds(budgetMs));
        var absent = await With(() => throw new NotSupportedException());
        Require(absent.State == ProgrammeAdState.Unknown && absent.Samples == 0 && absent.Caption == "未知",
            "无中文 OCR 返回未知");
        var failure = await With(() => new Unreadable());
        var text = JsonSerializer.Serialize(failure);
        Require(failure.State == ProgrammeAdState.Unknown && !failure.Cached && !text.Contains("trap") &&
            !text.Contains("private") && !text.Contains("never.invalid"), "OCR 异常不标为干净，不保存原文或异常内容");
        var timeout = await With(() => new WaitForCancel(), budgetMs: 350);
        Require(timeout.State == ProgrammeAdState.Unknown && timeout.Reason.Contains("超时")
            && timeout.Elapsed.TotalSeconds < 7, "识别超时停止本次解码器并返回未知");
        using var stop = new CancellationTokenSource(350);
        bool cancelled = false;
        try { await With(() => new WaitForCancel(), stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { cancelled = true; }
        Require(cancelled, "用户取消可打断解码/识别并释放并发名额");
        var miss = await ProgrammeAd.ScanAsync(Path.Combine(dir,"missing.mp4"), FFmpeg, clip.Info, default);
        Require(miss.State == ProgrammeAdState.Unknown && !miss.Cached, "缺失原片不判干净");
        var broken = Path.Combine(dir, "broken.mp4");
        await File.WriteAllTextAsync(broken, "not media");
        var corruption = await ProgrammeAd.ScanAsync(broken, FFmpeg, clip.Info, default);
        Require(corruption.State == ProgrammeAdState.Unknown && !corruption.Cached, "损坏视频不判干净");
        var mismatch = await ProgrammeAd.ScanAsync(clip.File, FFmpeg, clip.Info with { Duration = clip.Info.Duration + 90 }, default);
        Require(mismatch.State == ProgrammeAdState.Unknown, "解码提前结束不假报完整覆盖");
        var fresh = await Scan(clip, hash);
        var cached = await Scan(clip, hash);
        Require(!fresh.Cached && cached.Cached && fresh.State == cached.State && cached.Hits.SequenceEqual(fresh.Hits),
            "成功结果按文件摘要与实物信息命中，失败重试不沿用未知");
        if (cached.Hits.Length > 0)
        {
            cached.Hits[0] = new(0,"edited","not a report");
            var repeat = await Scan(clip, hash);
            Require(repeat.Hits.SequenceEqual(fresh.Hits), "调用方不能污染共享识别结果");
        }
        File.SetLastWriteTimeUtc(clip.File, File.GetLastWriteTimeUtc(clip.File).AddSeconds(1));
        var changed = await Scan(clip, hash);
        Require(!changed.Cached, "同路径素材更新后失效");
        var report = JsonSerializer.Serialize(changed);
        Require(!report.Contains("新葡京") && !report.Contains("TEST.INVALID") &&
            !report.Contains(clip.File) && !report.Contains(hash), "报告中无网址、原片路径、OCR 原文与文件指纹");
    }

    static void CueChecks()
    {
        var nowhere = ProgrammeAd.Confidence.None;
        var clear = ProgrammeAd.Confidence.Clear;
        Require(ProgrammeAd.Classify(ProgrammeAd.Simplify("Casino Deposit Bonus Sign Up Now")).Level==clear,
            "英文博彩奖励和明确推广邀约共同命中");
        Require(ProgrammeAd.Classify(ProgrammeAd.Simplify("Warning! Casino Deposit Bonus Sign Up Now")).Level==nowhere&&
            ProgrammeAd.Classify(ProgrammeAd.Simplify("We meet near the casino tonight")).Level==nowhere,
            "普通英语对白和风险提示不能作为推广");
        Require(PlaybackIdentity.DisplayTitle("今天会下雨吗？")=="今天会下雨吗？"&&
            PlaybackIdentity.DisplayTitle("节目？token=123")=="未命名作品"&&
            PlaybackIdentity.DisplayTitle("节目 https://example.invalid？")=="未命名作品",
            "保留中文作品名末尾问号，隐藏链接和令牌");
        string[] acceptable = [ "我昨晚在赌场赢了很多钱", "我在澳门赌场注册了", "不要相信网络博彩注册送现金",
            "反诈提醒：切勿扫码下载领取红包", "赌博有害健康", "字幕組 WWW.TEST.INVALID",
            "大家都知道赌博有风险", "下一集进入澳门新葡京", "为了上学注册一个新账号", "广告之后马上回来",
            "本节目由中国电视台播出", "You can watch the show at WWW.TEST.INVALID" ];
        Require(acceptable.All(line => ProgrammeAd.Classify(ProgrammeAd.Simplify(line)).Level == nowhere),
            "正常对白、戒赌公益提示、字幕和普通网址不触发拦截");
        var promo = ProgrammeAd.Measure([new("體育博彩", 10, 10, 128, 30), new("立即註冊", 12, 36, 130, 60)]);
        Require(promo.Level == clear, "相邻繁体营销行可组成证据");
        var unrelated = ProgrammeAd.Measure([new("體育博彩", 10, 10, 128, 30), new("立即註冊", 650, 460, 930, 490)]);
        Require(unrelated.Level == nowhere, "画面角落与底部或另一侧不串联成证据");
        var weak = ProgrammeAd.Classify(ProgrammeAd.Simplify("新葡京会员专区"));
        Require(ProgrammeAd.Summarize([weak, weak], default).State == ProgrammeAdState.Suspected, "重复弱线索仅标可疑");
        foreach(string credit in new[]{"星空字幕组 WWW.TEST.INVALID","压制：小明","翻译组 校对：小蓝",
            "番薯动漫 官方网站 WWW.TEST.INVALID","稀饭 NEXT 官方网址 https://test.invalid",
            "稀饭动漫 官方入口 TEST.INVALID","番鼠动漫 出品","稀飯 NEXT 來源 WWW.TEST.INVALID",
            "字幕組 製作 由小明壓製","谨防扫码下载诈骗","不要扫描二维码领取福利","今天要注册一个账号"}){
            var ordinary=ProgrammeAd.Classify(ProgrammeAd.Simplify(credit));
            Require(ProgrammeAd.Summarize([ordinary,ordinary],default).State==ProgrammeAdState.NoEvidence,
                "普通署名、对白及防骗提醒不误封 "+credit);
        }
        foreach(string promotion in new[]{"扫码下载","注册福利","TEST.INVALID 扫码下载",
            "稀饭 NEXT 官方网站 TEST.INVALID 扫码下载","番薯动漫 官方网址 TEST.INVALID 注册福利",
            "稀饭 NEXT 官网 TEST.INVALID 澳门新葡京 注册送彩金",
            "星空字幕组 扫码下载 WWW.TEST.INVALID","压制：小明 扫码领红包","翻译组 注册领取福利",
            "新用户注册送 TEST.INVALID","掃碼下載","註冊即送大禮包","立即扫描下方二维码免费下载",
            "扫码 · 下载","首充送大礼","SCAN TO DOWNLOAD","SIGN UP BONUS"}){
            var call=ProgrammeAd.Classify(ProgrammeAd.Simplify(promotion));
            Require(ProgrammeAd.Summarize([call],default) is {State:ProgrammeAdState.Detected,ConfirmedHit:not null},
                "消费引流独立拦截 "+promotion);
        }
        Require(ProgrammeAd.Measure([new("星空字幕组 扫码",110,100,330,135),new("下载",130,140,245,165)]).Level==clear,
            "同一署名区内拆行扫码下载仍拦截");
        Require(ProgrammeAd.Measure([new("扫码",10,10,105,30),new("下载",600,440,700,466)]).Level==nowhere,
            "不同区域不拼凑下载邀请");
        var small=ProgrammeAd.Measure([new("星空字幕组",30,30,220,59)]);
        var large=ProgrammeAd.Measure([new("压制：星空字幕组",120,200,840,300)]);
        var sequence=Enumerable.Repeat(small,200).ToArray();
        Require(!small.LargeCredit&&large.LargeCredit&&ProgrammeAd.Summarize(sequence,default).CreditObstructionAt==null,
            "角落小署名贯穿全片也放行");
        sequence[0]=sequence[1]=sequence[2]=sequence[99]=sequence[100]=large;
        Require(ProgrammeAd.Summarize(sequence,default).CreditObstructionAt==null,"片头和短暂大字不判持续遮挡");
        sequence[101]=large;
        Require(ProgrammeAd.Summarize(sequence,default) is {CreditObstructionAt:297,State:ProgrammeAdState.NoEvidence,ConfirmedHit:null},
            "片中持续大署名单列遮挡，不产生广告证据");
        Require(ProgrammeAd.Measure([new("星空字幕组",20,20,160,40),new("新葡京 注册送彩金",20,55,250,80)]).Level==clear,
            "普通字幕署名不能掩盖同屏博彩推广");
        var link = ProgrammeAd.Classify(ProgrammeAd.Simplify("CASINO JOIN NOW"));
        Require(ProgrammeAd.Summarize([link], default).State == ProgrammeAdState.Suspected &&
            ProgrammeAd.Summarize([link, link], default).State == ProgrammeAdState.Detected,
            "博彩邀约需连续画面印证");
        Require(ProgrammeAd.Summarize([link, weak, link], default).State == ProgrammeAdState.Suspected,
            "不连续的邀约线索不能升级为确证");
        var mixed = ProgrammeAd.Summarize([weak, default, weak, promo, default, weak], default);
        Require(mixed.State == ProgrammeAdState.Detected && mixed.Hits[0].Seconds == 9 &&
            mixed.Hits[0].Reason == promo.Reason && mixed.Hits[1].Seconds == 0,
            "早先的弱线索不会抢占黑名单或记录中的首次确认时间");
        var mostlyWeak = Enumerable.Range(0, 40).Select(i => i%2==0 ? weak : default).Append(promo).ToArray();
        Require(ProgrammeAd.Summarize(mostlyWeak, default).Hits is { Length:16 } capped && capped[0].Seconds == 120,
            "可疑线索超过上限仍优先保留确证时间");
        Require(ProgrammeAd.Summarize([], default).State == ProgrammeAdState.Unknown,
            "未取得采样时保留未知");
        var cap = new ProgrammeAd.Captions();
        for (int i = 0; i < 12; i++)
            cap.Read(i*3, [new("禁止转载本站专用", 360, 480, 600, 516),
                new("我们真的该出发了", 0, 480, 210, 516),
                new("你今天怎么这么早", 324, 20, 612, 58)]);
        var lines = new List<string>();
        cap.Emit((_, s) => lines.Add(s));
        Require(lines.Count == 0, "固定水印、顶部和角落文字不能判字幕");
    }
}
