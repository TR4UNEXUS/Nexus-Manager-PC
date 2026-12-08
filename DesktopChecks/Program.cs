await SaveAndArtworkChecks.Run();
HatsCardDataTests.Run();
await LocalPackTests.Run();
NexusPackUpgradeTests.Run();
await BrowserBatchChecks.Run();
CleanupChecks.Run();
ModLabelChecks.Run();
await UploadChecks.Run();

await NetworkExplorerChecks.Run();
