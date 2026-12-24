# Dot-source this file to read WinFIMLog events with their named fields.
$WinFIMLogProvider = 'DeltaZulu-WinFIMLog-Monitor'
$WinFIMLogChannel = "$WinFIMLogProvider/Operational"

function Get-WinFIMLogEvent {
    # Returns events that carry the event's fields in a Fields property.
    param([datetime]$StartTime, [int[]]$Id, [int]$MaxEvents)
    $filter = @{ LogName = $WinFIMLogChannel; ProviderName = $WinFIMLogProvider }
    if ($StartTime) { $filter.StartTime = $StartTime }
    if ($Id) { $filter.Id = $Id }
    $limit = @{}
    if ($MaxEvents) { $limit.MaxEvents = $MaxEvents }
    Get-WinEvent -FilterHashtable $filter @limit -ErrorAction SilentlyContinue | ForEach-Object {
        $_ | Add-Member -NotePropertyName Fields -NotePropertyValue (Get-WinFIMLogFields $_) -PassThru
    }
}

function Get-WinFIMLogFields($Record) {
    $fields = @{}
    foreach ($data in ([xml]$Record.ToXml()).Event.EventData.Data) { $fields[$data.Name] = [string]$data.'#text' }
    $fields
}
