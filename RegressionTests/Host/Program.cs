// A separate process, because the config is only read once, when the app starts.
Console.WriteLine("CacheMaxSizeInGb=" + VRCVideoCacher.ConfigManager.Config.CacheMaxSizeInGb);
