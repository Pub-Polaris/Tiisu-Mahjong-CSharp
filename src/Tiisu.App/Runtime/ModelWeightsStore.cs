using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Tiisu.App.Runtime;

/// <summary>
/// 7Neuu 权重外置存储：安装包不带权重，运行时从 HuggingFace / 镜像下载。
/// 只写用户数据目录，先写临时文件，校验 JSON 结构后再原子替换。
/// </summary>
public static class ModelWeightsStore
{
    public const string FileName = "policy_weights_v4.json";
    private const long MaxBytes = 32L * 1024 * 1024;
    private const string ExpectedSha256 = "B3650D2819D6BD3FEC75805A83F994EDA9E7A0696F25599D14C5951C2B581680";

    public static string DirectoryPath => Path.Combine(AppData.Current, "models");
    public static string FilePath => Path.Combine(DirectoryPath, FileName);
    public static bool IsInstalled => File.Exists(FilePath);

    /// <summary>主地址 + 镜像地址；后面可根据仓库版本增加。</summary>
    public static IReadOnlyList<Uri> Sources { get; } = new[]
    {
        new Uri("https://huggingface.co/PP12546/Tiisu-Mahjong-MLP/resolve/main/" + FileName),
        new Uri("https://hf-mirror.com/PP12546/Tiisu-Mahjong-MLP/resolve/main/" + FileName),
    };

    public static void EnsureDirectory() => Directory.CreateDirectory(DirectoryPath);

    /// <summary>下载并校验；成功返回 true。失败不抛，调用方可回退为“无权重对局”。</summary>
    public static async Task<bool> DownloadAsync(
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        EnsureDirectory();
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        foreach (Uri uri in Sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string temp = FilePath + ".tmp";
            try
            {
                using HttpResponseMessage response = await http.GetAsync(
                    uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    continue;
                }

                long? length = response.Content.Headers.ContentLength;
                if (length is > MaxBytes)
                {
                    continue;
                }

                await using (Stream input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None,
                    81920, useAsync: true))
                {
                    var buffer = new byte[81920];
                    long total = 0;
                    int read;
                    while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        total += read;
                        if (total > MaxBytes)
                        {
                            throw new InvalidDataException("weights too large");
                        }

                        await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        if (length is > 0)
                        {
                            progress?.Report(Math.Clamp(total / (double)length.Value, 0, 1));
                        }
                    }
                }

                if (!Validate(temp) || !ValidateHash(temp))
                {
                    File.Delete(temp);
                    continue;
                }

                File.Move(temp, FilePath, overwrite: true);
                progress?.Report(1);
                return true;
            }
            catch (OperationCanceledException)
            {
                TryDelete(temp);
                throw;
            }
            catch
            {
                TryDelete(temp);
            }
        }

        return false;
    }

    /// <summary>权重 JSON 的最低结构校验；不做执行，只确保加载器能读。</summary>
    public static bool Validate(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxBytes)
            {
                return false;
            }

            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("features", out JsonElement features)
                || features.GetInt32() != 339
                || !root.TryGetProperty("layers", out JsonElement layers)
                || layers.ValueKind != JsonValueKind.Array
                || layers.GetArrayLength() < 3)
            {
                return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>下载文件的 SHA-256 必须与权重发布版本一致。</summary>
    public static bool ValidateHash(string path)
    {
        try
        {
            byte[] hash = SHA256.HashData(File.ReadAllBytes(path));
            return string.Equals(Convert.ToHexString(hash), ExpectedSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 临时文件清理失败不阻塞游戏。
        }
    }
}
