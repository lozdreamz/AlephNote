param(
    [Parameter(Mandatory = $true)] [string] $Contract,
    [Parameter(Mandatory = $true)] [string] $Output
)

$ErrorActionPreference = 'Stop'

function Assert-Contract($condition, [string] $property) {
    if (!$condition) {
        throw "Invalid note format contract '$Contract' at $property."
    }
}

function Assert-Properties($object, [string[]] $names, [string] $property) {
    Assert-Contract ($object -is [PSCustomObject]) $property
    $actual = @($object.psobject.Properties.Name)
    Assert-Contract ($actual.Count -eq $names.Count -and !($names | Where-Object { $_ -cnotin $actual })) $property
}

function Quote-CSharp([string] $value) {
    return '"' + $value.Replace('\', '\\').Replace('"', '\"') + '"'
}

try {
    $utf8 = New-Object System.Text.UTF8Encoding($false, $true)
    $format = [IO.File]::ReadAllText($Contract, $utf8) | ConvertFrom-Json
    Assert-Properties $format @('id', 'version', 'fileName', 'encoding', 'frontmatter', 'body', 'folder', 'modified') '$'
    Assert-Contract ($format.id -is [string] -and $format.id -cmatch '^[a-z][a-z0-9.-]+$') '$.id'
    Assert-Contract ($format.version -is [int] -and $format.version -eq 1) '$.version'
    Assert-Contract ($format.body -ceq 'markdown' -and $format.folder -ceq 'relative-path' -and $format.modified -ceq 'file-mtime') '$.body, $.folder, $.modified'

    $name = $format.fileName
    Assert-Properties $name @('uuidFormat', 'extension', 'writeCase', 'readCase', 'allowZeroUuid') '$.fileName'
    Assert-Contract ($name.uuidFormat -ceq 'N' -and $name.extension -is [string] -and $name.extension -cmatch '^\.[a-z]+$') '$.fileName UUID format or extension'
    Assert-Contract ($name.writeCase -ceq 'lower' -and $name.readCase -ceq 'insensitive' -and $name.allowZeroUuid -is [bool] -and !$name.allowZeroUuid) '$.fileName casing or zero UUID'

    $encoding = $format.encoding
    Assert-Properties $encoding @('name', 'readBom', 'writeBom', 'rejectInvalidBytes') '$.encoding'
    Assert-Contract ($encoding.name -ceq 'UTF-8' -and $encoding.readBom -is [bool] -and $encoding.readBom -and
        $encoding.writeBom -is [bool] -and !$encoding.writeBom -and $encoding.rejectInvalidBytes -is [bool] -and $encoding.rejectInvalidBytes) '$.encoding'

    $frontmatter = $format.frontmatter
    Assert-Properties $frontmatter @('syntax', 'delimiter', 'writeLineEnding', 'fields') '$.frontmatter'
    Assert-Contract ($frontmatter.syntax -ceq 'YAML' -and $frontmatter.delimiter -is [string] -and $frontmatter.delimiter -cmatch '^-{3,}$' -and
        $frontmatter.writeLineEnding -ceq 'LF') '$.frontmatter syntax, delimiter or line ending'
    $fields = $frontmatter.fields
    Assert-Properties $fields @('title', 'created', 'tags', 'pinned') '$.frontmatter.fields'
    Assert-Properties $fields.title @('type', 'required') '$.frontmatter.fields.title'
    Assert-Properties $fields.created @('type', 'required', 'default', 'readPattern', 'writeFormat', 'timezone') '$.frontmatter.fields.created'
    Assert-Properties $fields.tags @('type', 'required', 'default') '$.frontmatter.fields.tags'
    Assert-Properties $fields.pinned @('type', 'required', 'default') '$.frontmatter.fields.pinned'
    Assert-Contract ($fields.title.type -ceq 'string' -and $fields.title.required -is [bool] -and $fields.title.required) '$.frontmatter.fields.title'
    Assert-Contract ($fields.created.type -ceq 'datetime' -and $fields.created.required -is [bool] -and !$fields.created.required -and $null -eq $fields.created.default -and
        $fields.created.timezone -ceq 'UTC' -and $fields.created.readPattern -is [string] -and $fields.created.writeFormat -is [string] -and
        $fields.created.readPattern -cmatch '^\^.+\$$' -and $fields.created.writeFormat -cmatch "^[a-zA-Z0-9.:'+-]+$") '$.frontmatter.fields.created'
    $datePattern = [regex]::new($fields.created.readPattern)
    $sample = ([DateTimeOffset] '2026-12-24T08:30:01.1234567Z').ToString($fields.created.writeFormat, [Globalization.CultureInfo]::InvariantCulture)
    Assert-Contract ($sample -ceq '2026-12-24T08:30:01.1234567Z' -and $datePattern.IsMatch($sample) -and $datePattern.IsMatch('2026-12-24T08:30:00Z') -and
        !$datePattern.IsMatch('2026-12-24T08:30:00+01:00')) '$.frontmatter.fields.created timestamp format'
    Assert-Contract ($fields.tags.type -ceq 'string[]' -and $fields.tags.required -is [bool] -and !$fields.tags.required -and
        $fields.tags.default -is [array] -and $fields.tags.default.Length -eq 0) '$.frontmatter.fields.tags'
    Assert-Contract ($fields.pinned.type -ceq 'boolean' -and $fields.pinned.required -is [bool] -and !$fields.pinned.required -and
        $fields.pinned.default -is [bool]) '$.frontmatter.fields.pinned'

    $constants = [ordered]@{
        Id = Quote-CSharp $format.id
        Version = $format.version
        UuidFormat = Quote-CSharp $name.uuidFormat
        UuidLength = [Guid]::Empty.ToString($name.uuidFormat).Length
        Extension = Quote-CSharp $name.extension
        ReadBom = $encoding.readBom.ToString().ToLowerInvariant()
        WriteBom = $encoding.writeBom.ToString().ToLowerInvariant()
        RejectInvalidBytes = $encoding.rejectInvalidBytes.ToString().ToLowerInvariant()
        Delimiter = Quote-CSharp $frontmatter.delimiter
        NewLine = '"\n"'
        Title = Quote-CSharp $fields.psobject.Properties['title'].Name
        Created = Quote-CSharp $fields.psobject.Properties['created'].Name
        CreatedPattern = Quote-CSharp $fields.created.readPattern
        CreatedFormat = Quote-CSharp $fields.created.writeFormat
        Tags = Quote-CSharp $fields.psobject.Properties['tags'].Name
        Pinned = Quote-CSharp $fields.psobject.Properties['pinned'].Name
        DefaultPinned = $fields.pinned.default.ToString().ToLowerInvariant()
    }
    $lines = foreach ($entry in $constants.GetEnumerator()) {
        $type = if ($entry.Value -is [int]) { 'int' } elseif ($entry.Value.StartsWith('"')) { 'string' } else { 'bool' }
        "        internal const $type $($entry.Key) = $($entry.Value);"
    }
    $source = (@('// Generated from StorageFormat/note-format.json.', 'namespace AlephNote.Plugins.Filesystem', '{',
        '    internal static class NoteFormat', '    {') + $lines + @('    }', '}', '')) -join "`n"
    [void] [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Output))
    [IO.File]::WriteAllText($Output, $source, $utf8)
}
catch {
    [Console]::Error.WriteLine("Could not generate NoteFormat from '$Contract'. " + $_.Exception.Message)
    exit 1
}
