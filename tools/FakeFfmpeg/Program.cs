// 自测用的假 ffmpeg：不做真正的封装，只是把每个 -i 输入按顺序拼进输出文件。
// 这样能验证「调用参数、退出码、清理分轨、改回正式文件名」这条链路，而不依赖机器上装了 ffmpeg。
var argv = Environment.GetCommandLineArgs().Skip(1).ToList();

var inputs = new List<string>();

for (var i = 0; i < argv.Count - 1; i++)
{
    if (argv[i] == "-i") inputs.Add(argv[i + 1]);
}

var output = argv.Count > 0 ? argv[^1] : "";

if (inputs.Count == 0 || string.IsNullOrWhiteSpace(output))
{
    Console.Error.WriteLine("fake-ffmpeg: 参数不完整");
    return 2;
}

using (var destination = File.Create(output))
{
    foreach (var input in inputs)
    {
        using var source = File.OpenRead(input);
        source.CopyTo(destination);
    }
}

Console.Error.WriteLine($"fake-ffmpeg: 合并 {inputs.Count} 个输入 -> {output}");
return 0;
