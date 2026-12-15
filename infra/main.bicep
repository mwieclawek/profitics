targetScope = 'resourceGroup'

@description('Azure region for all resources (default: Resource Group location, recommended: austriaeast).')
param location string = resourceGroup().location

@description('Container App resource name.')
param containerAppName string = 'ca-profitics-web'

@description('Environment prefix for Storage, SQL Server, Log Analytics, and Container Apps Environment.')
param baseName string = 'profiticsprod'

@description('Container image reference in GHCR (e.g. ghcr.io/<owner>/profitics-web:latest).')
param imageTag string = 'ghcr.io/owner/profitics-web:latest'

@description('Optional SQL Server name override (must be globally unique lowercase).')
param sqlServerName string = 'sql-${baseName}-${uniqueString(resourceGroup().id)}'

@description('Azure SQL Database name.')
param sqlDatabaseName string = 'ProfiticsDb'

@secure()
@description('Azure SQL Server administrator login.')
param sqlAdminLogin string

@secure()
@description('Azure SQL Server administrator password.')
param sqlAdminPassword string

@secure()
@description('Shared secret required in X-Cron-Secret header for POST /api/cron/daily-sync.')
param cronApiKey string

@secure()
@description('Initial admin@profitics.local password used only if dbo.AppUsers is empty.')
param defaultAdminPassword string

@description('Optional GHCR username when pulling a private container image.')
param ghcrUsername string = ''

@secure()
@description('Optional GHCR Personal Access Token when pulling a private container image.')
param ghcrToken string = ''

var uniqueSuffix = take(uniqueString(resourceGroup().id), 6)
var storageAccountName = toLower('st${take(baseName, 14)}${uniqueSuffix}')
var logAnalyticsName = 'log-${baseName}'
var containerEnvName = 'cae-${baseName}'
var usePrivateRegistry = !empty(ghcrUsername) && !empty(ghcrToken)

resource storageAccount 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: storageAccountName
  location: location
  sku: {
    name: 'Standard_LRS'
  }
  kind: 'StorageV2'
  properties: {
    accessTier: 'Hot'
    allowBlobPublicAccess: false
    supportsHttpsTrafficOnly: true
    minimumTlsVersion: 'TLS1_2'
  }
}

resource sqlServer 'Microsoft.Sql/servers@2023-08-01-preview' = {
  name: sqlServerName
  location: location
  properties: {
    administratorLogin: sqlAdminLogin
    administratorLoginPassword: sqlAdminPassword
    version: '12.0'
    minimalTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
  }
}

resource sqlAllowAzureServices 'Microsoft.Sql/servers/firewallRules@2023-08-01-preview' = {
  parent: sqlServer
  name: 'AllowAllWindowsAzureIps'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

resource sqlDatabase 'Microsoft.Sql/servers/databases@2023-08-01-preview' = {
  parent: sqlServer
  name: sqlDatabaseName
  location: location
  sku: {
    name: 'GP_S_Gen5'
    tier: 'GeneralPurpose'
    family: 'Gen5'
    capacity: 1
  }
  properties: {
    collation: 'SQL_Latin1_General_CP1_CI_AS'
    maxSizeBytes: 34359738368 // 32 GiB covered by Azure SQL Free Offer
    autoPauseDelay: 15
    minCapacity: json('0.5')
    useFreeLimit: true
    freeLimitExhaustionBehavior: 'AutoPause'
    requestedBackupStorageRedundancy: 'Local'
  }
}

resource logAnalytics 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: logAnalyticsName
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
  }
}

resource containerAppEnv 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: containerEnvName
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logAnalytics.properties.customerId
        sharedKey: logAnalytics.listKeys().primarySharedKey
      }
    }
  }
}

var sqlConnectionString = 'Server=tcp:${sqlServer.properties.fullyQualifiedDomainName},1433;Initial Catalog=${sqlDatabaseName};Persist Security Info=False;User ID=${sqlAdminLogin};Password=${sqlAdminPassword};MultipleActiveResultSets=True;Encrypt=True;TrustServerCertificate=False;Connection Timeout=30;'
var blobConnectionString = 'DefaultEndpointsProtocol=https;AccountName=${storageAccount.name};AccountKey=${storageAccount.listKeys().keys[0].value};EndpointSuffix=${environment().suffixes.storage}'

var baseSecrets = [
  {
    name: 'sql-connection-string'
    value: sqlConnectionString
  }
  {
    name: 'blob-connection-string'
    value: blobConnectionString
  }
  {
    name: 'cron-api-key'
    value: cronApiKey
  }
  {
    name: 'default-admin-password'
    value: defaultAdminPassword
  }
]

var registrySecrets = usePrivateRegistry ? [
  {
    name: 'ghcr-token'
    value: ghcrToken
  }
] : []

resource containerApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: containerAppName
  location: location
  properties: {
    managedEnvironmentId: containerAppEnv.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        allowInsecure: false
        transport: 'http'
      }
      registries: usePrivateRegistry ? [
        {
          server: 'ghcr.io'
          username: ghcrUsername
          passwordSecretRef: 'ghcr-token'
        }
      ] : []
      secrets: concat(baseSecrets, registrySecrets)
    }
    template: {
      containers: [
        {
          name: 'profitics-web'
          image: imageTag
          resources: {
            cpu: json('0.25')
            memory: '0.5Gi'
          }
          env: [
            { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
            { name: 'ASPNETCORE_URLS', value: 'http://+:8080' }
            { name: 'ConnectionStrings__DefaultConnection', secretRef: 'sql-connection-string' }
            { name: 'ConnectionStrings__BlobStorage', secretRef: 'blob-connection-string' }
            { name: 'Storage__Provider', value: 'AzureBlob' }
            { name: 'DataProtection__Storage', value: 'Database' }
            { name: 'Hangfire__Enabled', value: 'false' }
            { name: 'Swagger__Enabled', value: 'false' }
            { name: 'ForwardedHeaders__Enabled', value: 'true' }
            { name: 'Database__AutoMigrateOnStartup', value: 'true' }
            { name: 'DemoMode__Enabled', value: 'false' }
            { name: 'Ksef__Mode', value: 'Local' }
            { name: 'Cron__ApiKey', secretRef: 'cron-api-key' }
            { name: 'AUTH_DEFAULT_ADMIN_PASSWORD', secretRef: 'default-admin-password' }
          ]
          // All automatic ACA probes MUST hit DB-free /health so sleeping Azure SQL stays paused.
          probes: [
            {
              type: 'Startup'
              httpGet: {
                path: '/health'
                port: 8080
              }
              initialDelaySeconds: 5
              periodSeconds: 10
              timeoutSeconds: 3
              failureThreshold: 6
            }
            {
              type: 'Readiness'
              httpGet: {
                path: '/health'
                port: 8080
              }
              periodSeconds: 30
              timeoutSeconds: 3
              failureThreshold: 3
            }
            {
              type: 'Liveness'
              httpGet: {
                path: '/health'
                port: 8080
              }
              initialDelaySeconds: 15
              periodSeconds: 60
              timeoutSeconds: 3
              failureThreshold: 3
            }
          ]
        }
      ]
      scale: {
        minReplicas: 0
        maxReplicas: 1
      }
    }
  }
  dependsOn: [
    sqlAllowAzureServices
    sqlDatabase
  ]
}

output containerAppFqdn string = containerApp.properties.configuration.ingress.fqdn
output containerAppUrl string = 'https://${containerApp.properties.configuration.ingress.fqdn}'
output sqlServerFqdn string = sqlServer.properties.fullyQualifiedDomainName
output storageAccountName string = storageAccount.name
