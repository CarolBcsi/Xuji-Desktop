using Xuji.Core;
using System.Security.Cryptography;

HttpClient.DefaultProxy = new System.Net.WebProxy();
var manifest = new Uri("https://test-streams.mux.dev/x36xhzz/url_2/193039199_mp4_h264_aac_ld_7.m3u8");
var root = Path.Combine(Path.GetTempPath(), "XujiSmoke", Guid.NewGuid().ToString("N"));
if (!HttpClient.DefaultProxy.IsBypassed(manifest)) throw new InvalidOperationException();
Console.WriteLine($"direct {DateTimeOffset.Now:O} {manifest} {root}");
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
var path = await HlsDownload.DownloadAsync(manifest, root, args.Single(), new Progress<string>(Console.WriteLine), timeout.Token);
using var file = File.OpenRead(path);
Console.WriteLine($"{path} {file.Length} {Convert.ToHexString(await SHA256.HashDataAsync(file))}");

