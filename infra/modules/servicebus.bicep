// The user-registered topic and its two subscriptions. It can be deployed
// alone: see "Service Bus" in the README.

@description('Must be unique in Azure')
param namespaceName string

@description('Principal ID of the identity that publishes and consumes')
param principalId string

@allowed(['ServicePrincipal', 'User'])
@description('ServicePrincipal for a managed identity, User for "az login"')
param principalType string = 'ServicePrincipal'

param location string = resourceGroup().location
param tags object = {}

// Topics need Standard: Basic has only queues.
resource serviceBus 'Microsoft.ServiceBus/namespaces@2022-10-01-preview' = {
  name: namespaceName
  location: location
  tags: tags
  sku: {
    name: 'Standard'
    tier: 'Standard'
  }
  properties: {
    disableLocalAuth: true // no connection strings, only Entra identities
    minimumTlsVersion: '1.2'
  }
}

resource topic 'Microsoft.ServiceBus/namespaces/topics@2022-10-01-preview' = {
  parent: serviceBus
  name: 'user-registered'
  properties: {
    defaultMessageTimeToLive: 'P14D'
  }
}

// After 10 failed deliveries, about 20 minutes, Service Bus moves a message to the
// subscription's dead-letter queue.
resource subscriptions 'Microsoft.ServiceBus/namespaces/topics/subscriptions@2022-10-01-preview' = [
  for name in ['email-notification', 'audit-events']: {
    parent: topic
    name: name
    properties: {
      maxDeliveryCount: 10
      lockDuration: 'PT1M'
      deadLetteringOnMessageExpiration: true
    }
  }
]

// "Azure Service Bus Data Sender" and "Data Receiver", for this topic only.
var roleIds = [
  '69a216fc-b8fb-44d8-bc22-1f3c2cd27a39'
  '4f6d3b9b-027b-4f4c-9142-0e5a2a2247e0'
]

resource access 'Microsoft.Authorization/roleAssignments@2022-04-01' = [
  for roleId in roleIds: {
    name: guid(topic.id, principalId, roleId)
    scope: topic
    properties: {
      principalId: principalId
      principalType: principalType
      roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roleId)
    }
  }
]

output fullyQualifiedNamespace string = '${serviceBus.name}.servicebus.windows.net'
