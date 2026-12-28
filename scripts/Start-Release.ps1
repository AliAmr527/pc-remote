#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')]
    [string]$Tag
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = Split-Path -Parent $PSScriptRoot
if ((git -C $repo branch --show-current) -ne 'main' -or (git -C $repo status --porcelain)) {
    throw 'Switch to main and commit the release changes first.'
}
$head = git -C $repo rev-parse HEAD
if (git -C $repo tag --list $Tag) {
    if ((git -C $repo rev-list -n 1 $Tag) -ne $head) { throw "$Tag already points to another commit." }
} else {
    git -C $repo tag -a $Tag -m "PC Remote $Tag"
}

git -C $repo push --atomic origin 'refs/heads/main:refs/heads/main' "refs/tags/${Tag}:refs/tags/$Tag"
Write-Host "Pushed main and $Tag. Follow the Publish Windows installers workflow in GitHub Actions."
