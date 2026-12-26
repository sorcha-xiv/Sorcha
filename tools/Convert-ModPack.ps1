<#
.SYNOPSIS
Unpacks a mod pack's models into the folder layout Penumbra gives an installed mod, without Penumbra or the game.

.DESCRIPTION
The refit corpus gates read installed mods: a folder with a version 4 meta.json (DefaultData and Groups inline) and plain
.mdl files. This makes that folder from a download, laid out as Penumbra's importer would:
  .ttmp2, .ttmp  each option's body models (c0201 tops, legs and shoes), decoded from their SqPack blocks, under
                 <group>\<option>\<game path>, with the first detail level alone kept, as Penumbra does;
  .pmp           its models and option files, the older default_mod.json and group_*.json folded into meta.json;
  .zip, .7z      an archive holding a mod folder or packs. Of several packs, those naming -Body come first, and the
                 caller's -Accept says which one to keep.
A version 5 model stays one: Penumbra leaves those of a .ttmp2 as they are, and the refit reads both versions.
Textures, materials and the pack's metadata edits are left out: the gates read none of them.
A pack is untrusted: an entry whose path leaves the folder, a link, or a pack past the size limits is refused, and
nothing in it is run.
Returns one object: Folder (its name), Name, Pack (the file inside an archive), PackNamesBody, Models, Version5, Failed
(models that could not be decoded, with why).

.PARAMETER Pack
The downloaded file.

.PARAMETER Destination
The mods folder to make the mod's folder in.

.PARAMETER Name
The mod's name when the pack holds none.

.PARAMETER Body
A pattern naming the wanted body, for an archive of several packs.

.PARAMETER Accept
Called with the made folder's name; a pack it returns false for is removed again and the next one tried.

.PARAMETER SelfCheck
Converts made-up packs in the temporary folder and checks the result.

.EXAMPLE
.\tools\Convert-ModPack.ps1 -Pack .tmp\refit-sample\downloads\278071.ttmp2 -Destination .tmp\refit-sample\mods
#>
#Requires -Version 7.4
param(
    [string]$Pack,
    [string]$Destination,
    [string]$Name,
    [string]$Body,
    [scriptblock]$Accept,
    [switch]$SelfCheck
)

$ErrorActionPreference = 'Stop'
$maxListBytes = 64MB
$maxDataBytes = 8GB
$maxModelBytes = 256MB
$bodyModel = [regex]'(?i)^chara/equipment/(e\d{4})/model/c0201\1_(top|dwn|sho)\.mdl$'
$packTypes = '.ttmp2', '.ttmp', '.pmp'

# A name as Penumbra makes it a folder's.
function Get-FolderName([string]$Text) {
    $name = ($Text.Trim().Split([IO.Path]::GetInvalidFileNameChars()) -join '_').TrimEnd('.', ' ')
    if ($name) { $name } else { '_' }
}

# The name, numbered when it is taken.
function Get-FreeName([string]$Text, [Collections.Generic.HashSet[string]]$Taken) {
    $free = $Text
    for ($i = 2; -not $Taken.Add($free); $i++) {
        $free = "$Text ($i)"
    }
    $free
}

# The full path of an untrusted relative one, refused when it leaves the folder or names no plain file.
function Get-SafePath([string]$Folder, [string]$Relative) {
    $parts = $Relative.Replace('\', '/').Split('/')
    if ([IO.Path]::IsPathRooted($Relative) -or $parts.Where({ $_ -in '', '.', '..' -or $_.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0 }).Count -gt 0) {
        throw [IO.InvalidDataException]::new('The pack holds an unsafe path.')
    }
    $full = [IO.Path]::GetFullPath([IO.Path]::Combine($Folder, ($parts -join '\')))
    if (-not $full.StartsWith([IO.Path]::GetFullPath($Folder) + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw [IO.InvalidDataException]::new('The pack holds an unsafe path.')
    }
    $full
}

function Read-Entry($Entry, [long]$Limit) {
    if ($Entry.Length -gt $Limit) {
        throw [IO.InvalidDataException]::new("$($Entry.Name) is over the size limit.")
    }
    $from = $Entry.Open()
    $to = [IO.MemoryStream]::new()
    try {
        $from.CopyTo($to)
        , $to.ToArray()
    }
    finally {
        $from.Dispose()
    }
}

function ConvertFrom-PackJson([byte[]]$Bytes) {
    $options = [Text.Json.JsonDocumentOptions]@{ AllowTrailingCommas = $true; CommentHandling = 'Skip'; MaxDepth = 128 }
    , [Text.Json.Nodes.JsonNode]::Parse([Text.Encoding]::UTF8.GetString($Bytes).TrimStart([char]0xFEFF), $null, $options)
}

# A TexTools list as hashtables, keeping property names whatever their case.
function ConvertFrom-ListJson([byte[]]$Bytes) {
    [Text.Encoding]::UTF8.GetString($Bytes).TrimStart([char]0xFEFF) | ConvertFrom-Json -AsHashtable -Depth 100
}

# The model as Penumbra writes it: only its first detail level counts (MigrationManager.FixLodNum).
function Set-OneDetailLevel([byte[]]$Model) {
    $Model[64] = 1
    $names = [BitConverter]::ToUInt32($Model, 4) + 72
    $Model[$names + [BitConverter]::ToUInt32($Model, $names) + 4 + 22] = 1
}

# Reads one stored or deflated block at the stream's position into Out; returns how many bytes it says it holds.
function Read-Block([IO.Stream]$Stream, [IO.MemoryStream]$Out) {
    $head = [byte[]]::new(16)
    $Stream.ReadExactly($head, 0, 16)
    $packed, $size = [BitConverter]::ToInt32($head, 8), [BitConverter]::ToInt32($head, 12)
    # The game marks a stored block with this size.
    $stored = $packed -eq 32000
    $length = if ($stored) { $size } else { $packed }
    if ($length -lt 0 -or $length -gt 1MB -or $Out.Length -gt $maxModelBytes) {
        throw [IO.InvalidDataException]::new('a block has a bad size')
    }
    $bytes = [byte[]]::new($length)
    $Stream.ReadExactly($bytes, 0, $length)
    if ($stored) {
        $Out.Write($bytes)
    }
    else {
        $inflate = [IO.Compression.DeflateStream]::new([IO.MemoryStream]::new($bytes), [IO.Compression.CompressionMode]::Decompress)
        try { $inflate.CopyTo($Out) } finally { $inflate.Dispose() }
    }
    $size
}

# The .mdl file a SqPack model entry holds. Its header counts the blocks of eleven sections, in this order: the stack, the
# runtime data, then three detail levels each of vertex, edge and index data; the stored block sizes follow it. The blocks
# lie detail level by detail level.
function Read-SqPackModel([IO.Stream]$Stream, [long]$Offset) {
    $Stream.Position = $Offset
    $word = [byte[]]::new(4)
    $Stream.ReadExactly($word, 0, 4)
    $headSize = [BitConverter]::ToInt32($word, 0)
    if ($headSize -lt 208 -or $headSize -gt 1MB) {
        throw [IO.InvalidDataException]::new('its header has a bad size')
    }
    $head = [byte[]]::new($headSize)
    $Stream.Position = $Offset
    $Stream.ReadExactly($head, 0, $headSize)
    if ([BitConverter]::ToInt32($head, 4) -ne 3) {
        throw [IO.InvalidDataException]::new("it is stored as type $([BitConverter]::ToInt32($head, 4)), not as a model")
    }
    $out = [IO.MemoryStream]::new()
    $out.Position = 68
    $sizes = [int[]]::new(11)
    $starts = [int[]]::new(11)
    $next = 0
    foreach ($section in 0, 1, 2, 5, 8, 3, 6, 9, 4, 7, 10) {
        $count = [BitConverter]::ToUInt16($head, 178 + 2 * $section)
        if ($count -eq 0) {
            continue
        }
        # Edge and index data follow their level's vertices.
        if ($section -lt 5) {
            $Stream.Position = $Offset + $headSize + [BitConverter]::ToUInt32($head, 112 + 4 * $section)
        }
        $starts[$section] = $out.Position
        for ($i = 0; $i -lt $count; $i++) {
            $at = $Stream.Position
            $sizes[$section] += Read-Block $Stream $out
            $Stream.Position = $at + [BitConverter]::ToUInt16($head, 208 + 2 * $next++)
        }
    }
    [byte[]]$model = $out.ToArray()
    [Array]::Copy($head, 20, $model, 0, 4)
    [BitConverter]::GetBytes($starts[1] - 68).CopyTo($model, 4)
    [BitConverter]::GetBytes($sizes[1]).CopyTo($model, 8)
    [Array]::Copy($head, 200, $model, 12, 4)
    foreach ($level in 0..2) {
        [BitConverter]::GetBytes($starts[2 + $level]).CopyTo($model, 16 + 4 * $level)
        [BitConverter]::GetBytes($starts[8 + $level]).CopyTo($model, 28 + 4 * $level)
        [BitConverter]::GetBytes($sizes[2 + $level]).CopyTo($model, 40 + 4 * $level)
        [BitConverter]::GetBytes($sizes[8 + $level]).CopyTo($model, 52 + 4 * $level)
    }
    [Array]::Copy($head, 204, $model, 64, 3)
    , $model
}

# Writes a list's body models under the folder; returns the game paths written.
function Expand-Models($Files, [IO.Stream]$Data, [string]$Folder, $Tally) {
    foreach ($file in $Files) {
        $path = "$($file.FullPath)"
        if (-not $bodyModel.IsMatch($path)) {
            continue
        }
        $to = Get-SafePath $Folder $path
        try {
            [byte[]]$model = Read-SqPackModel $Data ([long]$file.ModOffset)
            Set-OneDetailLevel $model
        }
        catch {
            $Tally.Failed.Add("${path}: $($_.Exception.InnerException.Message ?? $_.Exception.Message)")
            continue
        }
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($to))
        [IO.File]::WriteAllBytes($to, $model)
        $Tally.Models++
        if (([BitConverter]::ToUInt32($model, 0) -band 0xFF) -eq 5) {
            $Tally.Version5++
        }
        $path
    }
}

# An option's or the default data's files: each game path beside the file serving it, relative to the mod.
function Get-FileMap([string[]]$Paths, [string]$Prefix) {
    $map = [ordered]@{}
    foreach ($path in $Paths) {
        $map[$path] = ($Prefix + $path).Replace('/', '\')
    }
    $map
}

function Convert-TexToolsPack($Zip, [string]$Folder, $Tally) {
    $listEntry = $Zip.Entries.Where({ $_.Name -eq 'TTMPL.mpl' }, 'First')[0]
    $dataEntry = $Zip.Entries.Where({ $_.Name -eq 'TTMPD.mpd' }, 'First')[0]
    if (-not $listEntry -or -not $dataEntry) {
        throw [IO.InvalidDataException]::new('The pack lacks its list or its data.')
    }
    if ($dataEntry.Length -gt $maxDataBytes) {
        throw [IO.InvalidDataException]::new('The pack is over the size limit.')
    }
    [byte[]]$list = Read-Entry $listEntry $maxListBytes
    if ([Text.Encoding]::UTF8.GetString($list).Contains('"TTMPVersion"')) {
        $wanted = ConvertFrom-ListJson $list
    }
    else {
        # The first format: one file a line, and no name.
        $lines = [Text.Encoding]::UTF8.GetString($list).TrimStart([char]0xFEFF) -split '\r?\n' | Where-Object { $_.Trim() }
        $wanted = @{ SimpleModsList = @($lines | ForEach-Object { $_ | ConvertFrom-Json -AsHashtable }) }
    }
    $data = "$Folder.mpd"
    $from = $dataEntry.Open()
    $to = [IO.File]::Create($data)
    try { $from.CopyTo($to) } finally { $to.Dispose(); $from.Dispose() }
    $stream = [IO.File]::OpenRead($data)
    try {
        $default = @(Expand-Models $wanted.SimpleModsList $stream $Folder $Tally)
        $groups = [Collections.Generic.List[object]]::new()
        $groupNames = [Collections.Generic.HashSet[string]]::new()
        $folders = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($group in $wanted.ModPackPages.ModGroups | Where-Object { $_.GroupName -and $_.OptionList }) {
            $groupName = Get-FreeName $group.GroupName $groupNames
            $single = $group.SelectionType -ne 'Multi'
            $all = @($group.OptionList | Where-Object { $_.Name })
            $filled = @($all | Where-Object { @($_.ModsJsons).Count -gt 0 })
            # Penumbra holds 32 options in a group many can be on in.
            $size = if ($single) { [Math]::Max(1, $filled.Count) } else { 32 }
            $parts = if ($single) { 1 } else { 1 + [Math]::Floor($filled.Count / 32) }
            for ($part = 0; $part -lt $parts; $part++) {
                $name = if ($parts -eq 1) { $groupName } else { "$groupName, Part $($part + 1)" }
                $groupFolder = Get-FreeName (Get-FolderName $name) $folders
                $optionFolders = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
                $chosen = [long]0
                $options = [Collections.Generic.List[object]]::new()
                foreach ($option in $filled | Select-Object -Skip ($part * $size) -First $size) {
                    $inside = "$groupFolder/$(Get-FreeName (Get-FolderName $option.Name) $optionFolders)/"
                    if ($option.IsChecked) {
                        $chosen = if ($single) { $options.Count } else { $chosen -bor ([long]1 -shl $options.Count) }
                    }
                    $paths = @(Expand-Models $option.ModsJsons $stream (Join-Path $Folder $inside.Replace('/', '\').TrimEnd('\')) $Tally)
                    $options.Add([ordered]@{ Name = "$($option.Name)"; Description = "$($option.Description)"; Files = Get-FileMap $paths $inside })
                }
                # A group one is on in keeps its first empty option ("Off"), where the author put it. Penumbra adds it last and
                # leaves the chosen place as it was, so an "Off" put first becomes the default; so it does here.
                if ($single) {
                    $empty = $all | Where-Object { @($_.ModsJsons).Count -eq 0 } | Select-Object -First 1
                    if ($empty) {
                        $at = [Math]::Min([Array]::IndexOf($all, $empty), $options.Count)
                        $options.Insert($at, [ordered]@{ Name = "$($empty.Name)"; Description = "$($empty.Description)"; Files = [ordered]@{} })
                        if ($empty.IsChecked) {
                            $chosen = $at
                        }
                    }
                }
                $groups.Add([ordered]@{
                        Name = $name; Description = "$($group.Description)"; Priority = $groups.Count
                        Type = if ($single) { 'Single' } else { 'Multi' }; DefaultSettings = $chosen; Options = $options
                    })
            }
        }
    }
    finally {
        $stream.Dispose()
        [IO.File]::Delete($data)
    }
    $meta = [ordered]@{
        FileVersion = 4; Name = "$($wanted.Name)"; Author = "$($wanted.Author)"; Description = "$($wanted.Description)"
        Version = "$($wanted.Version)"; Website = "$($wanted.Url)"
        DefaultData = [ordered]@{ Files = Get-FileMap $default '' }; Groups = $groups
    }
    $null = [IO.Directory]::CreateDirectory($Folder)
    [IO.File]::WriteAllText((Join-Path $Folder 'meta.json'), ($meta | ConvertTo-Json -Depth 20))
    $meta.Name
}

# One meta.json of version 4 from a mod folder's option files, given by name.
function Join-ModMeta([hashtable]$Json) {
    $meta = ConvertFrom-PackJson $Json['meta.json']
    if ($meta['Groups'] -or $meta['DefaultData']) {
        return , $meta
    }
    $meta['FileVersion'] = 4
    if ($Json['default_mod.json']) {
        $meta['DefaultData'] = (ConvertFrom-PackJson $Json['default_mod.json']).DeepClone()
    }
    $groups = [Text.Json.Nodes.JsonArray]::new()
    foreach ($file in $Json.Keys | Where-Object { $_ -like 'group_*.json' } | Sort-Object) {
        $groups.Add((ConvertFrom-PackJson $Json[$file]).DeepClone())
    }
    $meta['Groups'] = $groups
    , $meta
}

function Convert-PenumbraPack($Zip, [string]$Folder, $Tally) {
    $metaEntry = $Zip.Entries.Where({ $_.Name -eq 'meta.json' }, 'First')[0]
    if (-not $metaEntry) {
        throw [IO.InvalidDataException]::new('The pack holds no meta.json.')
    }
    # The whole mod may lie one folder deep.
    $lead = $metaEntry.FullName.Replace('\', '/') -replace '[^/]+$'
    $json = @{}
    foreach ($entry in $Zip.Entries) {
        $path = $entry.FullName.Replace('\', '/')
        if (-not $entry.Name -or -not $path.StartsWith($lead)) {
            continue
        }
        $path = $path.Substring($lead.Length)
        if ($path -match '^(meta|default_mod|group_[^/]*)\.json$') {
            $json[$path] = Read-Entry $entry $maxListBytes
        }
        elseif ($path -like '*.mdl') {
            $to = Get-SafePath $Folder $path
            [byte[]]$model = Read-Entry $entry $maxModelBytes
            $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($to))
            [IO.File]::WriteAllBytes($to, $model)
            $Tally.Models++
            if ($model.Length -gt 4 -and ([BitConverter]::ToUInt32($model, 0) -band 0xFF) -eq 5) {
                $Tally.Version5++
            }
        }
    }
    $meta = Join-ModMeta $json
    $null = [IO.Directory]::CreateDirectory($Folder)
    [IO.File]::WriteAllText((Join-Path $Folder 'meta.json'), $meta.ToJsonString())
    "$($meta['Name'])"
}

# Converts one pack into its own folder; an archive's entries stay in it until each is checked.
function Convert-One([string]$File, [string]$Into, [string]$Fallback) {
    $tally = [pscustomobject]@{ Models = 0; Version5 = 0; Failed = [Collections.Generic.List[string]]::new() }
    $work = Join-Path $Into ('.converting-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    $zip = [IO.Compression.ZipFile]::OpenRead($File)
    try {
        $texTools = $zip.Entries.Where({ $_.Name -eq 'TTMPL.mpl' }, 'First').Count -gt 0
        $named = if ($texTools) { Convert-TexToolsPack $zip $work $tally } else { Convert-PenumbraPack $zip $work $tally }
        $label = if ($named) { $named } else { $Fallback }
        $base = Get-FolderName $label
        # The gates name a sheet after the mod and its option, and a worker's folders are deep.
        if ($base.Length -gt 70) {
            $base = $base.Substring(0, 70).TrimEnd('.', ' ')
        }
        $folder = $base
        for ($i = 2; [IO.Directory]::Exists((Join-Path $Into $folder)); $i++) {
            $folder = "$base ($i)"
        }
        [IO.Directory]::Move($work, (Join-Path $Into $folder))
        [pscustomobject]@{ Folder = $folder; Name = $label; Models = $tally.Models; Version5 = $tally.Version5; Failed = @($tally.Failed) }
    }
    finally {
        $zip.Dispose()
        if ([IO.Directory]::Exists($work)) {
            [IO.Directory]::Delete($work, $true)
        }
    }
}

# Unpacks an archive of packs with 7-Zip into a new folder, after reading its list, and returns the packs in it.
function Expand-Archive7([string]$File, [string]$Into) {
    $exe = @((Get-Command 7z -ErrorAction Ignore).Source, "$env:ProgramFiles\7-Zip\7z.exe") | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
    if (-not $exe) {
        throw '7-Zip is needed for this archive.'
    }
    # A password makes a locked archive fail instead of asking for one.
    $listing = & $exe l -slt -ba '-p-' -- $File 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw [IO.InvalidDataException]::new('7-Zip cannot list the archive (locked or damaged).')
    }
    $size = [long]0
    foreach ($line in $listing) {
        if ($line -match '^Path = (.+)$') { $null = Get-SafePath $Into $Matches[1].TrimEnd('\', '/') }
        elseif ($line -match '^Size = (\d+)$') { $size += [long]$Matches[1] }
        elseif ($line -match '^(Symbolic Link|Hard Link) = .+$') { throw [IO.InvalidDataException]::new('The archive holds a link.') }
    }
    if ($size -gt $maxDataBytes) {
        throw [IO.InvalidDataException]::new('The archive is over the size limit.')
    }
    $null = & $exe x -y -bd '-p-' "-o$Into" -- $File 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw [IO.InvalidDataException]::new('7-Zip cannot unpack the archive (locked or damaged).')
    }
    if (Get-ChildItem -LiteralPath $Into -Recurse -Force | Where-Object LinkType) {
        throw [IO.InvalidDataException]::new('The archive holds a link.')
    }
}

function Convert-Pack([string]$File, [string]$Into, [string]$Fallback, [string]$Wanted, [scriptblock]$Keep) {
    $null = [IO.Directory]::CreateDirectory($Into)
    $kind = [IO.Path]::GetExtension($File).ToLowerInvariant()
    $loose = $kind -notin $packTypes
    $temp = $null
    try {
        $candidates = @([pscustomobject]@{ File = $File; Inside = ''; Names = $false })
        if ($loose) {
            $temp = Join-Path $Into ('.unpacking-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
            $null = [IO.Directory]::CreateDirectory($temp)
            Expand-Archive7 $File $temp
            $packs = @(Get-ChildItem -LiteralPath $temp -Recurse -File | Where-Object { $_.Extension -in $packTypes })
            foreach ($meta in Get-ChildItem -LiteralPath $temp -Recurse -File -Filter 'meta.json') {
                # A mod folder packed as it is: made a .pmp for the one path that reads it.
                $made = Join-Path $temp ('{0}.pmp' -f [guid]::NewGuid().ToString('N'))
                [IO.Compression.ZipFile]::CreateFromDirectory($meta.DirectoryName, "$made.part", 'NoCompression', $false)
                [IO.File]::Move("$made.part", $made)
                $packs += [pscustomobject]@{ FullName = $made; Shown = [IO.Path]::GetRelativePath($temp, $meta.DirectoryName) }
            }
            if ($packs.Count -eq 0) {
                throw [IO.InvalidDataException]::new('The archive holds no mod pack.')
            }
            # File names join words with underscores, which count as letters.
            $candidates = @($packs | ForEach-Object {
                    $inside = $_.Shown ?? [IO.Path]::GetRelativePath($temp, $_.FullName)
                    [pscustomobject]@{ File = $_.FullName; Inside = $inside; Names = [bool]($Wanted -and $inside.Replace('_', ' ') -match $Wanted) }
                } | Sort-Object @{ Expression = 'Names'; Descending = $true }, Inside)
        }
        $made = $null
        $refused = [Collections.Generic.List[string]]::new()
        foreach ($candidate in $candidates) {
            if ($made) {
                [IO.Directory]::Delete((Join-Path $Into $made.Folder), $true)
                $made = $null
            }
            try {
                $made = Convert-One $candidate.File $Into $Fallback
            }
            catch {
                $refused.Add("$($candidate.Inside): $($_.Exception.Message)".TrimStart(':', ' '))
                continue
            }
            $made | Add-Member -NotePropertyMembers @{ Pack = $candidate.Inside; PackNamesBody = $candidate.Names; Packs = $candidates.Count }
            if (-not $Keep -or (& $Keep $made)) {
                return $made
            }
        }
        if ($made) {
            return $made
        }
        throw [IO.InvalidDataException]::new(($refused | Select-Object -First 3) -join '; ')
    }
    finally {
        if ($temp -and [IO.Directory]::Exists($temp)) {
            [IO.Directory]::Delete($temp, $true)
        }
    }
}

if ($SelfCheck) {
    $temp = Join-Path ([IO.Path]::GetTempPath()) "convert-modpack-$([guid]::NewGuid().ToString('N'))"
    $null = [IO.Directory]::CreateDirectory($temp)
    # A model as a SqPack file: a 256 byte header naming one stored block each for its stack, runtime, vertex and index data.
    $sqpack = {
        param([byte[][]]$Blocks)
        $head = [byte[]]::new(256)
        $put = { param($At, $Value) [BitConverter]::GetBytes($Value).CopyTo($head, $At) }
        & $put 0 256; & $put 4 3; & $put 8 (68 + ($Blocks | Measure-Object Length -Sum).Sum); & $put 20 0x1000005
        $sections = [IO.MemoryStream]::new()
        $offsets = @(foreach ($block in $Blocks) {
                [int]$sections.Position
                foreach ($word in 16, 0, 32000, $block.Length) { $sections.Write([BitConverter]::GetBytes([int]$word)) }
                $sections.Write($block)
                while ($sections.Position % 128) { $sections.WriteByte(0) }
            })
        # Offsets (from byte 112), first block, block count and each block's stored size, by section; empty ones stay 0.
        & $put 112 $offsets[0]; & $put 116 $offsets[1]; & $put 120 $offsets[2]; & $put 144 $offsets[3]
        $at = 0
        foreach ($place in 0, 1, 2, 8) {
            & $put (156 + 2 * $place) ([uint16]$at)
            & $put (178 + 2 * $place) ([uint16]1)
            & $put (208 + 2 * $at) ([uint16]($(if ($at -lt 3) { $offsets[$at + 1] } else { $sections.Length }) - $offsets[$at]))
            $at++
        }
        $head[204] = 3
        , ($head + $sections.ToArray())
    }
    $makePack = {
        param([string]$File, [Collections.IDictionary]$Entries)
        $zip = [IO.Compression.ZipFile]::Open($File, 'Create')
        foreach ($name in $Entries.Keys) {
            $to = $zip.CreateEntry($name).Open()
            [byte[]]$bytes = if ($Entries[$name] -is [string]) { [Text.Encoding]::UTF8.GetBytes($Entries[$name]) } else { $Entries[$name] }
            $to.Write($bytes)
            $to.Dispose()
        }
        $zip.Dispose()
        $File
    }
    $same = { param($What, $Got, $Want) if ("$Got" -ne "$Want") { throw "${What}: '$Got' instead of '$Want'." } }
    try {
        $runtime = [byte[]]::new(64)
        $runtime[4] = 4   # the string block's size, after the string count
        $runtime[34] = 3  # the model header's detail levels
        $model = & $sqpack ([byte[]]::new(136)), $runtime, ([byte[]](1..40)), ([byte[]](1..6))
        $top = 'chara/equipment/e0001/model/c0201e0001_top.mdl'
        $file = { param($Path) @{ FullPath = $Path; ModOffset = 0; ModSize = $model.Length } }
        $list = @{
            TTMPVersion = '1.3w'; Name = 'Dress: Bibo+'; Author = 'A'; Version = '1.0'; Description = 'D'; Url = ''; SimpleModsList = @()
            ModPackPages = @(@{ PageIndex = 0; ModGroups = @(
                        @{ GroupName = 'Top?'; SelectionType = 'Single'; OptionList = @(
                                @{ Name = 'Off'; ModsJsons = @(); IsChecked = $false }
                                @{ Name = 'Bibo M'; ModsJsons = @((& $file $top), (& $file 'chara/x.tex')); IsChecked = $true }) }
                        @{ GroupName = 'Extra'; SelectionType = 'Multi'; OptionList = @(
                                @{ Name = 'a'; ModsJsons = @((& $file 'chara/x.tex')); IsChecked = $false }
                                @{ Name = 'b'; ModsJsons = @((& $file $top)); IsChecked = $true }) }) })
        } | ConvertTo-Json -Depth 10
        $mods = Join-Path $temp 'mods'
        $made = Convert-Pack (& $makePack "$temp\a.ttmp2" ([ordered]@{ 'TTMPL.mpl' = $list; 'TTMPD.mpd' = $model })) $mods 'x'
        & $same 'The folder, models, old models and failures' "$($made.Folder), $($made.Models), $($made.Version5), $($made.Failed)" 'Dress_ Bibo+, 2, 2, '
        $meta = Get-Content -LiteralPath "$mods\Dress_ Bibo+\meta.json" -Raw | ConvertFrom-Json -AsHashtable
        & $same 'The groups' (($meta.Groups | ForEach-Object { "$($_.Name)/$($_.Type)/$($_.DefaultSettings)/$($_.Options.Name -join '+')" }) -join ', ') 'Top?/Single/0/Off+Bibo M, Extra/Multi/2/a+b'
        & $same 'The served file' $meta.Groups[0].Options[1].Files[$top] "Top_\Bibo M\$($top.Replace('/', '\'))"
        $bytes = [IO.File]::ReadAllBytes("$mods\Dress_ Bibo+\Top_\Bibo M\$top")
        & $same 'The decoded model' "$($bytes.Length), $($bytes[64]), $($bytes[68 + 136 + 34]), $($bytes[68 + 200]), $([BitConverter]::ToInt32($bytes, 16))" "$(68 + 136 + 64 + 46), 1, 1, 1, $(68 + 200)"

        # The older option files, one folder deep, and the pack for the wanted body out of two.
        $old = { param($Label) [ordered]@{ 'm/meta.json' = "{`"FileVersion`":3,`"Name`":`"$Label`"}"; 'm/default_mod.json' = '{"Files":{}}'; 'm/group_002_b.json' = '{"Name":"b"}'; 'm/group_001_a.json' = '{"Name":"a"}'; 'm/t.mdl' = $bytes; 'm/t.tex' = 'x' } }
        $null = & $makePack "$temp\Dress_Bibo.pmp" (& $old 'One')
        $null = & $makePack "$temp\Dress_Rue.pmp" (& $old 'Two')
        $both = & $makePack "$temp\both.zip" ([ordered]@{ 'Dress_Bibo.pmp' = [IO.File]::ReadAllBytes("$temp\Dress_Bibo.pmp"); 'Dress_Rue.pmp' = [IO.File]::ReadAllBytes("$temp\Dress_Rue.pmp") })
        $made = Convert-Pack $both $mods 'x' '\brue\b'
        & $same 'The pack taken' "$($made.Folder), $($made.Pack), $($made.PackNamesBody), $($made.Packs)" 'Two, Dress_Rue.pmp, True, 2'
        $meta = Get-Content -LiteralPath "$mods\Two\meta.json" -Raw | ConvertFrom-Json -AsHashtable
        & $same 'The joined option files' "$($meta.FileVersion), $($meta.Groups.Name -join '+'), $($meta.ContainsKey('DefaultData'))" '4, a+b, True'
        & $same 'The files kept' ((Get-ChildItem -LiteralPath "$mods\Two" -Name) -join ', ') 'meta.json, t.mdl'
        $made = Convert-Pack $both $mods 'x' '\brue\b' { param($Result) $Result.Name -eq 'One' }
        & $same 'The pack accepted' "$($made.Folder), $([IO.Directory]::Exists("$mods\Two (2)"))" 'One, False'

        foreach ($bad in '../out.mdl', 'C:/out.mdl', 'a//b.mdl') {
            $message = try { "made $((Convert-Pack (& $makePack "$temp\$([guid]::NewGuid()).pmp" ([ordered]@{ 'meta.json' = '{"Name":"n"}'; $bad = 'x' })) $mods 'x').Folder)" } catch { $_.Exception.Message }
            & $same "A pack holding $bad" $message 'The pack holds an unsafe path.'
        }
        & $same 'What is left over' ((Get-ChildItem -LiteralPath $mods -Name | Sort-Object) -join ', ') 'Dress_ Bibo+, One, Two'
    }
    finally {
        [IO.Directory]::Delete($temp, $true)
    }
    Write-Output 'The mod pack self-check passed.'
    return
}

if (-not $Pack -or -not $Destination) {
    throw 'Pass -Pack and -Destination.'
}
$file = (Resolve-Path -LiteralPath $Pack).Path
$into = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
Convert-Pack $file $into $(if ($Name) { $Name } else { [IO.Path]::GetFileNameWithoutExtension($file) }) $Body $Accept
