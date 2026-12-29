# Deletes the Service Bus namespace with every message in it.
#
#   ./delete-namespace.ps1 -ResourceGroup <group> -Name <name>
param(
    [Parameter(Mandatory)] [string] $ResourceGroup,
    [Parameter(Mandatory)] [string] $Name
)
$ErrorActionPreference = 'Stop'

az servicebus namespace delete --resource-group $ResourceGroup --name $Name
if ($LASTEXITCODE -ne 0) { throw 'The namespace was not deleted.' }
Write-Output "Deleted $Name"
