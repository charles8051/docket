using Microsoft.Windows.AI.MachineLearning;

// Usage: docket-winml list | install
// Prints one line per provider: name, certification, ready state. `install` also asks Windows to make each certified
// provider ready, which downloads and installs it machine-wide when it is missing. Exits 1 when any install failed.
if (args is not ["list"] and not ["install"])
{
    Console.Error.WriteLine("usage: docket-winml list | install");
    return 2;
}

var install = args[0] == "install";
var failed = false;
foreach (var provider in ExecutionProviderCatalog.GetDefault().FindAllProviders())
{
    Console.WriteLine($"{provider.Name}\t{provider.Certification}\t{provider.ReadyState}");
    if (!install || provider.Certification != ExecutionProviderCertification.Certified)
        continue;
    var result = await provider.EnsureReadyAsync();
    Console.WriteLine($"{provider.Name}\tinstall\t{result.Status}{(string.IsNullOrEmpty(result.DiagnosticText) ? "" : "\t" + result.DiagnosticText)}");
    failed |= result.Status != ExecutionProviderReadyResultState.Success;
}

return failed ? 1 : 0;
