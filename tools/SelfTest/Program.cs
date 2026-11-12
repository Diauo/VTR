if (args.Length != 2)
{
    Console.WriteLine("usage: SelfTest <control-url> <callsign>");
    return 2;
}
return VTR.Selftest.RunAsync(args[0], args[1]).GetAwaiter().GetResult();
