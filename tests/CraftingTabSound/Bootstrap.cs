using System;
using System.IO;
using System.Linq;
using System.Reflection;

internal static class Program
{
    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            foreach (var root in args.Concat(new[] { AppDomain.CurrentDomain.BaseDirectory }))
            {
                var path = Path.Combine(root, new AssemblyName(e.Name).Name + ".dll");
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        try
        {
            Assembly.GetExecutingAssembly().GetType("Fixture", true)!
                .GetMethod("Run", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, new object[] { args });
            return 0;
        }
        catch (Exception error) { System.Console.Error.WriteLine(error); return 1; }
    }
}
