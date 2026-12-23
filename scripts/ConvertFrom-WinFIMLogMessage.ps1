# Dot-source this file. It turns the key-value Event Log message back into an object with the
# envelope properties and a nested fields object, both using the names defined in ADR-0012.
function ConvertFrom-WinFIMLogMessage {
    param([Parameter(Mandatory, ValueFromPipeline)][string]$Message)
    process {
        $envelopeNames = 'schemaVersion', 'eventId', 'recordType', 'occurredAt', 'recordId', 'scopeHash'
        $envelope = [ordered]@{}
        $fields = [ordered]@{}
        foreach ($line in $Message -split '\r?\n') {
            # The space is optional because an empty last value can lose it when Windows renders the event.
            if ($line -notmatch '^(?<name>[^:]+):(?: (?<value>.*))?$') { throw "Message line is not a 'Name: value' pair: $line" }
            $value = [string]$Matches['value']
            $name = $Matches['name'] -replace ' ', ''
            $name = $name.Substring(0, 1).ToLowerInvariant() + $name.Substring(1)
            if ($value -ceq 'None') { $value = $null }
            if ($name -cin $envelopeNames) { $envelope[$name] = $value } else { $fields[$name] = $value }
        }
        foreach ($name in $envelopeNames) {
            if ($null -eq $envelope[$name]) { throw "Message has no '$name' value." }
        }
        $envelope['fields'] = [pscustomobject]$fields
        [pscustomobject]$envelope
    }
}
