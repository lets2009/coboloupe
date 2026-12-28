using System.Text;
using CoboLoupe.Server;

// VS Code 拡張の裏で動く。標準入力から 1 行 1 件の JSON を受け取り、標準出力に 1 行 1 件で返す。
var utf8 = new UTF8Encoding(false);
using var input = new StreamReader(Console.OpenStandardInput(), utf8);
using var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };
using var service = new ViewerService();
while (input.ReadLine() is { } line)
    if (line.Length > 0) output.WriteLine(service.Handle(line));
