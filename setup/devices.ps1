# Removes what the MicPilot microphone leaves in Windows' list of devices. Needs administrator rights.
#   (nothing)  only leftovers that are no longer plugged in, also those of the former name MultiMic
#   -All       everything; for the uninstall
# 1209:0001 is a test number that other projects may use as well, so the name must fit too.
param([switch]$All)
$ours = Get-PnpDevice | Where-Object { ($_.InstanceId -like 'USB\VID_1209&PID_0001*' -or $_.InstanceId -like 'SWD\MMDEVAPI\*') -and $_.FriendlyName -match '^(MicPilot|MultiMic)$|\((\d+- )?(MicPilot|MultiMic)\)$' }
$parents = @($ours | Where-Object InstanceId -like 'USB\*' | ForEach-Object { (Get-PnpDeviceProperty -InstanceId $_.InstanceId -KeyName DEVPKEY_Device_Parent -ErrorAction SilentlyContinue).Data } | Where-Object { $_ -like 'USB\VID_1209&PID_0001\*' })
# A device that is gone no longer tells its parent; the serial numbers of MicPilot do.
$parents += Get-PnpDevice | Where-Object { $_.InstanceId -match '^USB\\VID_1209&PID_0001\\000[1-3]$' } | ForEach-Object InstanceId
$list = @($ours) + @($parents | Sort-Object -Unique | ForEach-Object { Get-PnpDevice -InstanceId $_ -ErrorAction SilentlyContinue })
foreach ($d in $list | Where-Object { $_ -and ($All -or -not $_.Present) } | Sort-Object InstanceId -Unique) {
    "$($d.FriendlyName)  $($d.InstanceId)"
    if (-not $env:MICPILOT_ONLY_LOOK) { & "$env:SystemRoot\System32\pnputil.exe" /remove-device $d.InstanceId | Out-Null }
}
exit 0
