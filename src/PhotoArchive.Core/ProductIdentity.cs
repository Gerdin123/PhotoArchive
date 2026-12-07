using System.Reflection;

namespace PhotoArchive.Core;

public static class ProductIdentity
{
    public static string Name { get; } = typeof(ProductIdentity).Assembly.GetCustomAttribute<AssemblyProductAttribute>()!.Product;
    public static string Publisher { get; } = typeof(ProductIdentity).Assembly.GetCustomAttribute<AssemblyCompanyAttribute>()!.Company;
    public static string InstallerPackageId { get; } = Metadata("InstallerPackageId");
    public static string UserDataDirectoryName { get; } = Metadata("UserDataDirectoryName");
    public static string UpdateRepositoryUrl { get; } = Metadata("UpdateRepositoryUrl");

    private static string Metadata(string key) => typeof(ProductIdentity).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(item => item.Key == key).Value!;
}
