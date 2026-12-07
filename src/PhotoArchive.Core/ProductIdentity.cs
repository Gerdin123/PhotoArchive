using System.Reflection;

namespace PhotoArchive.Core;

public static class ProductIdentity
{
    public static string Name { get; } = typeof(ProductIdentity).Assembly.GetCustomAttribute<AssemblyProductAttribute>()!.Product;
    public static string Publisher { get; } = typeof(ProductIdentity).Assembly.GetCustomAttribute<AssemblyCompanyAttribute>()!.Company;
}
