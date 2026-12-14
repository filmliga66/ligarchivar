using System.Collections.Immutable;
using System.IO.Abstractions;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using FL.LigArchivar.Core.Utilities;

namespace FL.LigArchivar.Core.Data;

public partial class EventDirectory : IFileSystemItem
{
    private const int MinStartNumber = 1;
    private const int MaxFileNumber = 999;
    private const string InvalidNameRenameMessage = "Der Veranstaltungsordner hat einen ungültigen Namen. Dateien können hier nicht umbenannt werden.";
    private readonly ILogger _logger;

    private EventDirectory(
        IDirectoryInfo directory,
        IFileSystemItem? parent,
        bool isValid,
        string clubChar,
        string year,
        string month,
        string day,
        string eventName,
        ILogger logger)
    {
        Name = directory.Name;
        Directory = directory;
        Parent = parent;
        IsValid = isValid;
        ClubChar = clubChar;
        Year = year;
        Month = month;
        Day = day;
        EventName = eventName;
        FilePrefix = clubChar.Length == 0 ? string.Empty : $"{clubChar}_{year}-{month}-{day}_";
        Children = ImmutableList<DataFiles>.Empty;
        _logger = logger;
    }

    public string Name { get; }
    public bool IsValid { get; }
    public IFileSystemItem? Parent { get; }
    public IDirectoryInfo Directory { get; }
    public string ClubChar { get; }
    public string Year { get; }
    public string Month { get; }
    public string Day { get; }
    public string EventName { get; }
    public string FilePrefix { get; }
    public IImmutableList<DataFiles> Children { get; private set; }
    public IImmutableList<UnassignedXmpSidecar> UnassignedSidecars { get; private set; } =
        ImmutableList<UnassignedXmpSidecar>.Empty;

    public void LoadChildren()
    {
        (Children, UnassignedSidecars) = GroupFiles(Directory.GetFiles().Select(file => new DataFile(file)));
    }

    private (IImmutableList<DataFiles> Groups, IImmutableList<UnassignedXmpSidecar> Unassigned)
        GroupFiles(IEnumerable<DataFile> files)
    {
        var groups = new Dictionary<string, DataFiles>(StringComparer.OrdinalIgnoreCase);
        var children = ImmutableList.CreateBuilder<DataFiles>();
        var sidecars = new List<DataFile>();

        foreach (var file in files)
        {
            if (XmpAssociation.IsSidecar(file))
            {
                sidecars.Add(file);
            }
            else if (!groups.TryGetValue(file.Name, out var existing))
            {
                var dataFiles = new DataFiles(file, this);
                groups.Add(file.Name, dataFiles);
                children.Add(dataFiles);
            }
            else
            {
                existing.AddFile(file);
            }
        }

        var unassigned = ImmutableList.CreateBuilder<UnassignedXmpSidecar>();
        if (sidecars.Count > 0)
        {
            var associations = new XmpAssociation(children);
            foreach (var sidecar in sidecars)
            {
                var isValid = DataFiles.IsValidFileName(sidecar, this, out var invalidReasons);
                if (associations.Attach(sidecar, isValid, invalidReasons) is { } reason)
                    unassigned.Add(new(sidecar, isValid, reason, invalidReasons));
            }
        }

        return (children.ToImmutable(), unassigned.ToImmutable());
    }

    public RenamePlan PlanRename(int startNumber, IReadOnlyList<string>? fileOrder = null,
        Func<RenamePlan, IReadOnlySet<string>>? findProtectedDngs = null)
    {
        EnsureValidNameForRename();
        if (startNumber is < MinStartNumber or > MaxFileNumber)
            throw new RenameException($"Die Startnummer muss zwischen {MinStartNumber} und {MaxFileNumber} liegen.");

        var groups = GetOrderedChildren(fileOrder).Where(group => !group.IsIgnored).ToArray();
        var additionalNumbers = GetAdditionalNumbers(groups);
        if ((long)startNumber + additionalNumbers > MaxFileNumber)
        {
            var range = GetRenameStartRange(additionalNumbers);
            throw new RenameException(range.Max < range.Min
                ? $"Für diese Dateiliste stehen nur {MaxFileNumber} fortlaufende Nummern zur Verfügung."
                : $"Bei Startnummer {startNumber} würde die letzte Dateinummer {MaxFileNumber} überschreiten. "
                    + $"Zulässige Startnummern für diese Dateiliste: {range.Min} bis {range.Max}.");
        }

        var targets = new RenameTargets(Directory);
        var number = startNumber;
        var entries = groups.Select(group =>
        {
            var baseName = group.IsDngDeletionCandidate ? null : FormattableString.Invariant($"{FilePrefix}{number++:000}");
            var groupEntries = group.PlanDestinations(baseName);
            targets.Reserve(groupEntries);
            return groupEntries;
        }).ToImmutableArray();
        return CompleteRenamePlan(entries, findProtectedDngs);
    }

    public RenamePlan PlanRenameByDateTime(Func<RenamePlan, IReadOnlySet<string>>? findProtectedDngs = null)
    {
        EnsureValidNameForRename();
        var targets = new RenameTargets(Directory);
        var groups = Children.Where(group => !group.IsIgnored).ToArray();
        // Different extensions at the same date base name would merge groups.
        // Keep existing base names occupied, even when their sources will move or be deleted.
        var usedNames = Children.Select(group => group.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var planned = new Dictionary<DataFiles, ImmutableArray<RenameEntry>>();
        var byDate = new List<(DataFiles Group, string DateName)>();

        // Reserve all matching date names first, irrespective of filesystem order.
        foreach (var group in groups)
        {
            if (group.IsDngDeletionCandidate)
            {
                planned.Add(group, group.PlanDestinations(null));
                continue;
            }

            var dateName = group.GetDateBaseName();
            if (!IsMatchingDateName(group.Name, dateName))
            {
                byDate.Add((group, dateName));
                continue;
            }

            var entries = group.AllFiles().Select(file => new RenameEntry(file.FullName, file.FullName)).ToImmutableArray();
            targets.Reserve(entries);
            planned.Add(group, entries);
        }

        foreach (var (group, dateName) in byDate)
        {
            for (var suffix = 1; ; suffix++)
            {
                var candidate = suffix == 1 ? dateName : FormattableString.Invariant($"{dateName}_{suffix}");
                var entries = group.PlanDestinations(candidate);
                // Changing the base name can never fix duplicate destinations within a group.
                targets.EnsureDistinct(entries);
                if (usedNames.Contains(candidate) || !targets.TryReserve(entries, out _))
                    continue;

                usedNames.Add(candidate);
                planned.Add(group, entries);
                break;
            }
        }

        return CompleteRenamePlan(groups.Select(group => planned[group]).ToImmutableArray(), findProtectedDngs);
    }

    private RenamePlan CompleteRenamePlan(ImmutableArray<ImmutableArray<RenameEntry>> groups,
        Func<RenamePlan, IReadOnlySet<string>>? findProtectedDngs)
    {
        var plan = new RenamePlan(Directory.FullName, groups);
        if (findProtectedDngs is not null)
        {
            var protectedDngs = findProtectedDngs(plan);
            if (plan.HasDeletions && protectedDngs.Count > 0)
                plan = plan.PreserveFiles(protectedDngs);
        }

        ValidateXmpAssociations(plan);
        return plan;
    }

    private void ValidateXmpAssociations(RenamePlan plan)
    {
        var assigned = Children.SelectMany(group => group.Sidecars).ToArray();
        if (assigned.Length == 0 && UnassignedSidecars.Count == 0)
            return;

        var destinations = plan.Entries.ToDictionary(entry => entry.SourcePath, entry => entry.DestinationPath);
        string? FinalPath(DataFile file) => destinations.GetValueOrDefault(file.FullName, file.FullName);

        // Re-run the same grouping and matching on the paths that would exist after the complete plan,
        // including files left in place. FileInfo construction does not touch the target files.
        var resultingFiles = Children.SelectMany(group => group.AllFiles())
            .Concat(UnassignedSidecars.Select(sidecar => sidecar.File))
            .Select(FinalPath).OfType<string>()
            .Select(path => new DataFile(Directory.FileSystem.FileInfo.New(path)));
        var (result, _) = GroupFiles(resultingFiles);
        var resultingSidecars = result.SelectMany(group => group.Sidecars)
            .ToDictionary(sidecar => sidecar.File.FullName);

        foreach (var sidecar in UnassignedSidecars)
        {
            if (resultingSidecars.ContainsKey(sidecar.File.FullName))
                throw new RenameException(
                    $"Die bisher nicht zugeordnete XMP-Begleitdatei '{sidecar.File.NameWithExtension}' würde einem Medium zugeordnet.");
        }

        foreach (var sidecar in assigned)
        {
            var targetFiles = sidecar.TargetFiles.Select(FinalPath).ToHashSet();
            if (!resultingSidecars.TryGetValue(FinalPath(sidecar.File)!, out var resultingSidecar)
                || sidecar.ReferenceKind != resultingSidecar.ReferenceKind
                || !targetFiles.SetEquals(resultingSidecar.TargetFiles.Select(file => file.FullName)))
                throw new RenameException(
                    $"Die XMP-Zuordnung für '{sidecar.File.NameWithExtension}' würde verloren gehen oder sich ändern.");
        }
    }

    public void ExecuteRename(RenamePlan plan, bool allowDngDeletion = false, ILogger? logger = null,
        Action<RenameEntry>? onChanged = null)
    {
        if (plan.DirectoryPath != Directory.FullName)
            throw new ArgumentException("The rename plan belongs to a different event.", nameof(plan));
        EnsureValidNameForRename();
        if (plan.HasDeletions && !allowDngDeletion)
            throw new RenameException("Das endgültige Löschen der DNG-Dateien muss bestätigt werden.");

        logger ??= _logger;
        var file = Directory.FileSystem.File;
        try
        {
            foreach (var group in plan.Groups)
            foreach (var entry in group)
            {
                if (entry.DestinationPath == entry.SourcePath)
                    continue;

                try
                {
                    if (entry.DestinationPath is null)
                    {
                        if (!file.Exists(entry.SourcePath))
                            throw new FileNotFoundException("The file to delete no longer exists.", entry.SourcePath);
                        logger.LogInformation("Deleting file '{Source}'.", entry.SourcePath);
                        file.Delete(entry.SourcePath);
                    }
                    else
                    {
                        logger.LogInformation("Moving '{Source}' to '{Dest}'.", entry.SourcePath, entry.DestinationPath);
                        file.Move(entry.SourcePath, entry.DestinationPath, overwrite: false);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new RenameExecutionException(entry.SourcePath, entry.DestinationPath, ex);
                }
                onChanged?.Invoke(entry);
            }
        }
        catch (RenameExecutionException)
        {
            try
            {
                LoadChildren();
            }
            catch (Exception reloadError) when (reloadError is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(reloadError, "Could not reload '{Event}' after failed rename.", Directory.FullName);
            }
            throw;
        }

        try
        {
            LoadChildren();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RenameExecutionException(Name, ex);
        }
    }

    public EventContentSummary GetContentSummary()
    {
        var totalGroups = 0;
        var problemEntryCount = 0;
        var invalidNameCount = 0;
        var orphanedDngCount = 0;

        foreach (var group in Children)
        {
            if (group.IsIgnored)
                continue;

            totalGroups++;
            var hasInvalidName = !group.IsValid;
            var isOrphanedDng = group.IsDngDeletionCandidate;
            if (hasInvalidName)
                invalidNameCount++;
            if (isOrphanedDng)
                orphanedDngCount++;
            if (hasInvalidName || isOrphanedDng)
                problemEntryCount++;
        }

        var unassignedXmpCount = UnassignedSidecars.Count;
        foreach (var sidecar in UnassignedSidecars)
        {
            if (!sidecar.IsValid)
                invalidNameCount++;
            problemEntryCount++;
        }

        return new EventContentSummary(
            totalGroups,
            problemEntryCount,
            invalidNameCount,
            orphanedDngCount,
            unassignedXmpCount);
    }

    public RenameStartRange GetRenameStartRange() =>
        GetRenameStartRange(GetAdditionalNumbers(Children.Where(group => !group.IsIgnored)));

    private static int GetAdditionalNumbers(IEnumerable<DataFiles> groups) =>
        Math.Max(0, groups.Count(group => !group.IsDngDeletionCandidate) - 1);

    private static RenameStartRange GetRenameStartRange(int additionalNumbers) =>
        new(MinStartNumber, Math.Max(0, MaxFileNumber - additionalNumbers));

    private void EnsureValidNameForRename()
    {
        if (!IsValid)
            throw new RenameException(InvalidNameRenameMessage);
    }

    private static bool IsMatchingDateName(string name, string dateName)
    {
        if (name == dateName)
            return true;

        // Canonical suffixes are decimal integers starting at 2, without leading zeros.
        if (!name.StartsWith(dateName + "_", StringComparison.Ordinal))
            return false;
        var suffix = name.AsSpan(dateName.Length + 1);
        return !suffix.IsEmpty && suffix[0] != '0' && !suffix.ContainsAnyExceptInRange('0', '9')
            && (suffix.Length > 1 || suffix[0] >= '2');
    }

    // Delegate-compatible overload used by FileSystemItemBase / ClubDirectory
    public static bool TryCreate(
        IDirectoryInfo eventDirectory,
        IFileSystemItem? parent,
        out IFileSystemItem directory)
        => TryCreate(eventDirectory, parent, out directory, null);

    public static bool TryCreate(
        IDirectoryInfo eventDirectory,
        IFileSystemItem? parent,
        out IFileSystemItem directory,
        ILogger? logger)
    {
        var match = EventNamePattern().Match(eventDirectory.Name);

        var actualClubChar = match.Groups[1].Value;
        var actualYear = match.Groups[2].Value;
        var actualMonth = match.Groups[3].Value;
        var actualDay = match.Groups[4].Value;
        var actualEventName = match.Groups[5].Value;

        var isValid = IsValidName(match, parent);

        // Every directory below a club is an event and remains browsable even if its name could not be parsed.
        directory = new EventDirectory(
            eventDirectory, parent, isValid,
            actualClubChar, actualYear, actualMonth, actualDay, actualEventName,
            logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        return true;
    }

    public static bool IsValidName(string? name, IFileSystemItem? parent) =>
        name is not null && IsValidName(EventNamePattern().Match(name), parent);

    private static bool IsValidName(Match match, IFileSystemItem? parent) =>
        match.Success && parent.GetClubChar() == match.Groups[1].Value && parent.GetYear() == match.Groups[2].Value
        && Patterns.IsValidDate(match);

    [GeneratedRegex(Patterns.EventDirectory)]
    private static partial Regex EventNamePattern();

    private IEnumerable<DataFiles> GetOrderedChildren(IReadOnlyList<string>? fileOrder)
    {
        if (fileOrder == null || fileOrder.Count == 0)
            return Children;

        var lookup = Children.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<DataFiles>();

        foreach (var name in fileOrder)
        {
            if (name is not null && lookup.Remove(name, out var child))
                ordered.Add(child);
        }

        // Append any children not in fileOrder at the end
        foreach (var child in Children)
        {
            if (lookup.ContainsKey(child.Name))
                ordered.Add(child);
        }

        return ordered;
    }
}

/// <summary>Start numbers for the loaded file groups. A maximum below the minimum means no number fits.</summary>
public sealed record RenameStartRange(int Min, int Max);

public sealed record EventContentSummary(
    int TotalGroups,
    int ProblemEntryCount,
    int InvalidNameCount,
    int OrphanedDngCount,
    int UnassignedXmpCount)
{
    public bool HasProblems => ProblemEntryCount > 0;
}
