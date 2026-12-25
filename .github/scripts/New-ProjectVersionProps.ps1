[CmdletBinding()]
param(
	[string] $RepositoryRoot = (Get-Location).Path,
	[Parameter(Mandatory)] [ValidatePattern('^[0-9]+\.[0-9]+$')] [string] $BaseVersion,
	[Parameter(Mandatory)] [ValidatePattern('^[0-9]+$')] [string] $RunNumber,
	[string] $SelectedProjectPathsJson = '[]',
	[switch] $ResolvePublishedDependencyFloors,
	[scriptblock] $ReadPublishedVersionIndex
)

$ErrorActionPreference = 'Stop'

$resolvedRoot = (Resolve-Path -LiteralPath $RepositoryRoot).Path
$propsPath = Join-Path $resolvedRoot 'Directory.Build.props'
if (Test-Path -LiteralPath $propsPath) {
	throw "Refusing to overwrite existing file: $propsPath"
}

$selectedProjectPaths = @($SelectedProjectPathsJson | ConvertFrom-Json)
$selectedFullPaths = @($selectedProjectPaths | ForEach-Object {
	[System.IO.Path]::GetFullPath((Join-Path $resolvedRoot ([string] $_)))
} | Sort-Object -Unique)

# A package introduced after a release-line baseline may have no X.Y.0.
# Resolve only dependencies of selected packable projects, not unrelated
# package IDs. Source is current main, not necessarily its .0 baseline; select
# a real latest prior stable same-line floor (including .0 if it is latest).
$versionOverrides = [ordered]@{}
foreach ($selectedPath in $selectedFullPaths) {
	$versionOverrides[$selectedPath] = "$BaseVersion.$RunNumber"
}

if ($ResolvePublishedDependencyFloors) {
	if ($null -eq $ReadPublishedVersionIndex) {
		$ReadPublishedVersionIndex = {
			param([string] $PackageId)
			$id = [System.Uri]::EscapeDataString($PackageId.ToLowerInvariant())
			$response = Invoke-RestMethod -Uri "https://api.nuget.org/v3-flatcontainer/$id/index.json" -TimeoutSec 20
			return @($response.versions)
		}
	}
	$projects = @{}
	foreach ($projectFile in Get-ChildItem -LiteralPath $resolvedRoot -Recurse -Filter *.csproj -File) {
		$relativePath = [System.IO.Path]::GetRelativePath($resolvedRoot, $projectFile.FullName).Replace('\', '/')
		if ($relativePath -match '(^|/)(obj|bin)/') { continue }
		[xml] $projectXml = Get-Content -LiteralPath $projectFile.FullName
		$idNode = $projectXml.SelectSingleNode('//PackageId')
		$packableNode = $projectXml.SelectSingleNode('//IsPackable')
		$projects[$projectFile.FullName] = [PSCustomObject]@{
			PackageId = if ($null -eq $idNode -or [string]::IsNullOrWhiteSpace($idNode.InnerText)) { $projectFile.BaseName } else { $idNode.InnerText }
			IsPackable = -not ($null -ne $packableNode -and $packableNode.InnerText.Trim().Equals('false', [System.StringComparison]::OrdinalIgnoreCase))
			References = @($projectXml.SelectNodes('//ProjectReference') | ForEach-Object {
				if (-not [string]::IsNullOrWhiteSpace($_.Include)) {
					[System.IO.Path]::GetFullPath((Join-Path $projectFile.DirectoryName $_.Include))
				}
			})
		}
	}

	$visited = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
	$queue = [System.Collections.Generic.Queue[string]]::new()
	foreach ($selectedPath in $selectedFullPaths) {
		if ($projects.ContainsKey($selectedPath) -and $projects[$selectedPath].IsPackable) {
			$queue.Enqueue($selectedPath)
		}
	}
	while ($queue.Count -gt 0) {
		$path = $queue.Dequeue()
		if (-not $visited.Add($path) -or -not $projects.ContainsKey($path)) { continue }
		$projectInfo = $projects[$path]
		foreach ($reference in $projectInfo.References) { $queue.Enqueue($reference) }

		if (-not $projectInfo.IsPackable -or $versionOverrides.Contains($path)) { continue }
		$versions = @(& $ReadPublishedVersionIndex $projectInfo.PackageId)
		$pattern = '^' + [regex]::Escape($BaseVersion) + '\.[0-9]+$'
		$priorVersions = @($versions | Where-Object { $_ -match $pattern } | ForEach-Object { [version] $_ } |
			Where-Object { $_.Build -le [int] $RunNumber } | Sort-Object -Descending)
		if ($priorVersions.Count -eq 0) {
			throw "No published stable $BaseVersion dependency version exists for $($projectInfo.PackageId). Select it for an authorized release before packaging its consumers."
		}
		$floor = $priorVersions[0].ToString(3)
		if ($floor -eq "$BaseVersion.0") { continue }
		$versionOverrides[$path] = $floor
		Write-Host "Using latest previously published stable dependency floor $($projectInfo.PackageId) $floor."
	}
}

$document = [System.Xml.XmlDocument]::new()
$project = $document.CreateElement('Project')
$null = $document.AppendChild($project)
$project.SetAttribute('TreatAsLocalProperty', 'BUILD_BUILDNUMBER')

$defaults = $document.CreateElement('PropertyGroup')
$defaultVersion = $document.CreateElement('BUILD_BUILDNUMBER')
$defaultVersion.InnerText = "$BaseVersion.0"
$null = $defaults.AppendChild($defaultVersion)
$null = $project.AppendChild($defaults)

foreach ($selectedPath in $versionOverrides.Keys) {
	$propertyGroup = $document.CreateElement('PropertyGroup')
	$escapedPath = $selectedPath.Replace("'", "''")
	$propertyGroup.SetAttribute('Condition', "`$([System.String]::Copy('`$(MSBuildProjectFullPath)').Equals('$escapedPath', System.StringComparison.OrdinalIgnoreCase))")
	$selectedVersion = $document.CreateElement('BUILD_BUILDNUMBER')
	$selectedVersion.InnerText = $versionOverrides[$selectedPath]
	$null = $propertyGroup.AppendChild($selectedVersion)
	$null = $project.AppendChild($propertyGroup)
}

$settings = [System.Xml.XmlWriterSettings]::new()
$settings.Indent = $true
$settings.OmitXmlDeclaration = $true
$settings.Encoding = [System.Text.UTF8Encoding]::new($false)
$writer = [System.Xml.XmlWriter]::Create($propsPath, $settings)
try {
	$document.Save($writer)
}
finally {
	$writer.Dispose()
}

Write-Host "Generated $propsPath with $($versionOverrides.Count) project-specific version override(s)."
