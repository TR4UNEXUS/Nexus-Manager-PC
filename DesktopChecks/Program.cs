if (args is ["direct-compression", var keys, var package]) { await DirectCompressionChecks.Run(keys, package); return; }
await SaveAndArtworkChecks.Run();
HatsCardDataTests.Run();
await LocalPackTests.Run();
NexusPackUpgradeTests.Run();
await BrowserBatchChecks.Run();
CleanupChecks.Run();
ModLabelChecks.Run();
await UploadChecks.Run();

await NetworkExplorerChecks.Run();
