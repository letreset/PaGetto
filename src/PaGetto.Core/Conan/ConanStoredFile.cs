namespace PaGetto.Core.Conan;

/// <summary>
/// A file of a recipe revision or of a package revision, and the name of its
/// <see cref="Entities.ArtifactFile"/> row: <c>{rrev}/export/{path}</c> for a recipe file and
/// <c>{rrev}/package/{package id}/{prev}/{path}</c> for a package file. A recipe version stores the
/// files of all its revisions and binaries.
/// </summary>
public sealed class ConanStoredFile
{
    /// <summary>
    /// The manifest of a revision. Conan uploads it last, so a revision is complete once it is stored.
    /// </summary>
    public const string ManifestFile = "conanmanifest.txt";

    /// <summary>
    /// The recipe. A download of it counts as a download of the version.
    /// </summary>
    public const string RecipeFile = "conanfile.py";

    /// <summary>
    /// The settings, options and requirements of a binary.
    /// </summary>
    public const string InfoFile = "conaninfo.txt";

    /// <summary>
    /// The binary. A download of it counts as a download of the version.
    /// </summary>
    public const string PackageArchive = "conan_package.tgz";

    private const string ExportFolder = "export";
    private const string PackageFolder = "package";

    private ConanStoredFile(string recipeRevision, string packageId, string packageRevision, string path)
    {
        RecipeRevision = recipeRevision;
        PackageId = packageId;
        PackageRevision = packageRevision;
        Path = path;
    }

    public string RecipeRevision { get; }

    /// <summary>
    /// The package id, or null for a file of the recipe.
    /// </summary>
    public string PackageId { get; }

    /// <summary>
    /// The package revision, or null for a file of the recipe.
    /// </summary>
    public string PackageRevision { get; }

    /// <summary>
    /// The file's path below its revision, e.g. <c>conanfile.py</c>.
    /// </summary>
    public string Path { get; }

    public bool IsPackageFile => PackageId != null;

    /// <summary>
    /// Whether this is the manifest, which completes its revision.
    /// </summary>
    public bool IsManifest => Path == ManifestFile;

    /// <summary>
    /// Whether a download of the file counts as a download of its version: the recipe or the binary.
    /// </summary>
    public bool CountsAsDownload => IsPackageFile ? Path == PackageArchive : Path == RecipeFile;

    /// <summary>
    /// The name of the file's <see cref="Entities.ArtifactFile"/> row.
    /// </summary>
    public string FileName => IsPackageFile
        ? $"{GetPackageRevisionPrefix(RecipeRevision, PackageId, PackageRevision)}{Path}"
        : $"{GetRecipeRevisionPrefix(RecipeRevision)}{Path}";

    public static ConanStoredFile ForRecipe(string recipeRevision, string path)
    {
        return new ConanStoredFile(recipeRevision, null, null, path);
    }

    public static ConanStoredFile ForPackage(string recipeRevision, string packageId, string packageRevision, string path)
    {
        return new ConanStoredFile(recipeRevision, packageId, packageRevision, path);
    }

    /// <summary>
    /// What every file of a recipe revision and of its packages starts with: <c>{rrev}/</c>.
    /// </summary>
    public static string GetRevisionPrefix(string recipeRevision)
    {
        return recipeRevision + "/";
    }

    /// <summary>
    /// What the files of a recipe revision itself start with: <c>{rrev}/export/</c>.
    /// </summary>
    public static string GetRecipeRevisionPrefix(string recipeRevision)
    {
        return $"{recipeRevision}/{ExportFolder}/";
    }

    /// <summary>
    /// What the files of all binaries of a recipe revision start with, or of one package id when
    /// <paramref name="packageId"/> is given.
    /// </summary>
    public static string GetPackagePrefix(string recipeRevision, string packageId = null)
    {
        return packageId == null
            ? $"{recipeRevision}/{PackageFolder}/"
            : $"{recipeRevision}/{PackageFolder}/{packageId}/";
    }

    /// <summary>
    /// What the files of a package revision start with.
    /// </summary>
    public static string GetPackageRevisionPrefix(string recipeRevision, string packageId, string packageRevision)
    {
        return $"{recipeRevision}/{PackageFolder}/{packageId}/{packageRevision}/";
    }

    /// <summary>
    /// Reads the name of an <see cref="Entities.ArtifactFile"/> row of a Conan version.
    /// </summary>
    public static bool TryParse(string fileName, out ConanStoredFile file)
    {
        file = null;
        if (string.IsNullOrEmpty(fileName))
        {
            return false;
        }

        var parts = fileName.Split('/');
        if (parts.Length >= 3 && parts[1] == ExportFolder)
        {
            file = ForRecipe(parts[0], string.Join('/', parts, 2, parts.Length - 2));
            return true;
        }

        if (parts.Length >= 5 && parts[1] == PackageFolder)
        {
            file = ForPackage(parts[0], parts[2], parts[3], string.Join('/', parts, 4, parts.Length - 4));
            return true;
        }

        return false;
    }

    public override string ToString()
    {
        return FileName;
    }
}
