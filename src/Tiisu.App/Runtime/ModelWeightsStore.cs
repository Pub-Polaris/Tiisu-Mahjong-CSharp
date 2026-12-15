using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tiisu.Engine.Ai;

namespace Tiisu.App.Runtime;

/// <summary>
/// 7Neuu 权重外置存储：安装包不带权重，运行时从 HuggingFace / 镜像下载。
/// 优先 safetensors；旧 JSON 保留兼容。只写用户数据目录，先写临时文件，
/// 校验结构和 SHA-256 后再原子替换。
/// </summary>
public static class ModelWeightsStore
{
    public const string FileName = "policy_weights_v4.safetensors";
    public const string JsonFileName = "policy_weights_v4.json";
    private const long MaxBytes = 32L * 1024 * 1024;

    private sealed record Source(Uri Uri, string FileName, string Sha256);

    public static string DirectoryPath => Path.Combine(AppData.Current, "models");
    public static string FilePath => Path.Combine(DirectoryPath, FileName);
    public static string JsonPath => Path.Combine(DirectoryPath, JsonFileName);

    /// <summary>已安装的权重路径：safetensors 优先，旧 JSON 兼容。</summary>
    public static string? InstalledPath =>
        File.Exists(FilePath) ? FilePath : File.Exists(JsonPath) ? JsonPath : null;

    public static bool IsInstalled => InstalledPath is not null;

    private static readonly Source[] Sources =
    {
        new(new Uri("https://huggingface.co/PP12546/Tiisu-Mahjong-MLP/resolve/main/" + FileName),
            FileName, "1C7EA37E3942D2023D124BC4BF13B5FCDA97EE11915810BC77101CEC7878D2F4"),
        new(new Uri("https://hf-mirror.com/PP12546/Tiisu-Mahjong-MLP/resolve/main/" + FileName),
            FileName, "1C7EA37E3942D2023D124BC4BF13B5FCDA97EE11915810BC77101CEC7878D2F4"),
        new(new Uri("https://huggingface.co/PP12546/Tiisu-Mahjong-MLP/resolve/main/" + JsonFileName),
            JsonFileName, "B3650D2819D6BD3FEC75805A83F994EDA9E7A0696F25599D14C5951C2B581680"),
        new(new Uri("https://hf-mirror.com/PP12546/Tiisu-Mahjong-MLP/resolve/main/" + JsonFileName),
            JsonFileName, "B3650D2819D6BD3FEC75805A83F994EDA9E7A0696F25599D14C5951C2B581680"),
    };

    public static void EnsureDirectory() => Directory.CreateDirectory(DirectoryPath);

    /// <summary>下载并校验；成功返回 true。失败不抛，调用方可回退为“无权重对局”。</summary>
    public static async Task<bool> DownloadAsync(
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        EnsureDirectory();
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        foreach (Source source in Sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string target = Path.Combine(DirectoryPath, source.FileName);
            string temp = target + ".tmp" + Path.GetExtension(target);
            try
            {
                using HttpResponseMessage response = await http.GetAsync(
                    source.Uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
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

                bool valid = ValidateForFile(temp, source.FileName)
                    && string.Equals(Sha256Of(temp), source.Sha256, StringComparison.OrdinalIgnoreCase);
                if (!valid)
                {
                    TryDelete(temp);
                    continue;
                }

                File.Move(temp, target, overwrite: true);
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

    private static bool ValidateForFile(string path, string sourceFileName) =>
        string.Equals(Path.GetExtension(sourceFileName), ".safetensors", StringComparison.OrdinalIgnoreCase)
            ? NeuralPolicyAi.HasUsableWeights(path)
            : ValidateJson(path);

    /// <summary>旧 JSON 的最低结构校验。</summary>
    public static bool ValidateJson(string path)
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
            return root.TryGetProperty("features", out JsonElement features)
                   && features.GetInt32() == 339
                   && root.TryGetProperty("layers", out JsonElement layers)
                   && layers.ValueKind == JsonValueKind.Array
                   && layers.GetArrayLength() >= 3;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>兼容旧测试/调用名。</summary>
    public static bool Validate(string path) =>
        string.Equals(Path.GetExtension(path), ".safetensors", StringComparison.OrdinalIgnoreCase)
            ? NeuralPolicyAi.HasUsableWeights(path)
            : ValidateJson(path);

    public static bool ValidateHash(string path)
    {
        string name = Path.GetFileName(path);
        Source? source = Array.Find(Sources, s => string.Equals(s.FileName, name, StringComparison.OrdinalIgnoreCase));
        return source is not null
            && string.Equals(Sha256Of(path), source.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static string Sha256Of(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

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
