// Azure Communication Services for sending email. It can be deployed alone,
// without touching the other resources: see "Email" in the README.

@description('Name prefix for the two resources; must be unique in Azure')
param namePrefix string

@description('Principal ID of the managed identity that the API runs as')
param apiPrincipalId string

@description('Where Azure stores the email data. Cannot be changed later.')
param dataLocation string = 'India'

param tags object = {}

resource emailService 'Microsoft.Communication/emailServices@2023-04-01' = {
  name: '${namePrefix}-email'
  location: 'global'
  tags: tags
  properties: {
    dataLocation: dataLocation
  }
}

// A free azurecomm.net sender address that needs no DNS records.
resource domain 'Microsoft.Communication/emailServices/domains@2023-04-01' = {
  parent: emailService
  name: 'AzureManagedDomain'
  location: 'global'
  tags: tags
  properties: {
    domainManagement: 'AzureManaged'
  }
}

resource communicationService 'Microsoft.Communication/communicationServices@2023-04-01' = {
  name: '${namePrefix}-comm'
  location: 'global'
  tags: tags
  properties: {
    dataLocation: dataLocation
    linkedDomains: [
      domain.id
    ]
  }
}

// "Communication and Email Service Owner", for this one resource only.
var emailRoleId = '09976791-48a7-449e-bb21-39d1a415f350'

resource sendEmail 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(communicationService.id, apiPrincipalId, emailRoleId)
  scope: communicationService
  properties: {
    principalId: apiPrincipalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', emailRoleId)
  }
}

output endpoint string = 'https://${communicationService.properties.hostName}'
output senderAddress string = 'DoNotReply@${domain.properties.mailFromSenderDomain}'
