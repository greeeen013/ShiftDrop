# Lists the failed tests of `dotnet test --logger trx` runs as GitHub Actions errors.
param([Parameter(Mandatory)][string]$ResultsFolder)

Get-ChildItem $ResultsFolder -Filter *.trx -Recurse | ForEach-Object {
    $run = ([xml](Get-Content -LiteralPath $_.FullName -Raw)).TestRun
    foreach ($result in @($run.Results.UnitTestResult | Where-Object outcome -eq 'Failed')) {
        $info = $result.Output.ErrorInfo
        $text = "$($info.Message)`n$($info.StackTrace)"
        # Workflow commands take one line; %0A is a line break in them.
        $text = $text.Replace('%', '%25').Replace("`r", '').Replace("`n", '%0A')
        $title = $result.testName.Replace('%', '%25').Replace(':', '%3A').Replace(',', '%2C')
        "::error title=$title::$text"
    }
}
