# Installs the unsigned LogLens package and the Windows App Runtime it needs; run from an elevated PowerShell.
#Requires -RunAsAdministrator

$ErrorActionPreference = 'Stop'

foreach ($runtime in Get-ChildItem $PSScriptRoot -Filter 'Microsoft.WindowsAppRuntime*.msix') {
    try {
        Add-AppxPackage -Path $runtime.FullName
    }
    catch {
        Write-Host "Skipped $($runtime.Name): $($_.Exception.Message.Split([Environment]::NewLine)[0])"
    }
}

$app = Get-ChildItem $PSScriptRoot -Filter 'LogLens*.msix' | Select-Object -First 1
if (-not $app) {
    throw "No LogLens*.msix next to this script."
}

Add-AppxPackage -Path $app.FullName -AllowUnsigned
Write-Host "LogLens is installed. Start it from the Start menu."
