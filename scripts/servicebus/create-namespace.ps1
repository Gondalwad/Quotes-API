# Creates the Service Bus namespace, the user-registered topic and its two
# subscriptions, and gives an identity access. Safe to run again.
#
#   ./create-namespace.ps1 -ResourceGroup <group> -Name <unique name>
#
# Access goes to the signed-in user, or to a managed identity when
# -ManagedIdentityPrincipalId is given.
param(
    [Parameter(Mandatory)] [string] $ResourceGroup,
    [Parameter(Mandatory)] [string] $Name,
    [string] $ManagedIdentityPrincipalId
)
$ErrorActionPreference = 'Stop'

function Assert-AzSucceeded { if ($LASTEXITCODE -ne 0) { throw 'The Azure CLI command failed.' } }

az provider register --namespace Microsoft.ServiceBus --wait
Assert-AzSucceeded

$principalId = $ManagedIdentityPrincipalId
$principalType = 'ServicePrincipal'
if (-not $principalId) {
    $principalId = az ad signed-in-user show --query id -o tsv
    Assert-AzSucceeded
    $principalType = 'User'
}

az deployment group create `
    --resource-group $ResourceGroup `
    --name servicebus `
    --template-file (Join-Path $PSScriptRoot '../../infra/modules/servicebus.bicep') `
    --parameters namespaceName=$Name principalId=$principalId principalType=$principalType `
    --query properties.outputs.fullyQualifiedNamespace.value -o tsv
Assert-AzSucceeded
