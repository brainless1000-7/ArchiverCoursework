using System.Text;
using Archiver.Tests.Framework;

Console.OutputEncoding = Encoding.UTF8;
var filter = args.Length > 0 ? args[0] : null;
return await TestRunner.RunAsync(filter);
