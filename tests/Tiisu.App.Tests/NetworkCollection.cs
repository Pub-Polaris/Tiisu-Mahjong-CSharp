using Xunit;

namespace Tiisu.App.Tests;

/// <summary>
/// 使用真实 loopback TCP、HostEngine、PeerClient 的集成测试。
/// 这些测试对线程池、端口和墙钟敏感，必须与其他 collection 串行，
/// 避免全量并行时互相抢资源造成假失败。
/// </summary>
[CollectionDefinition("Network", DisableParallelization = true)]
public sealed class NetworkCollection
{
}
