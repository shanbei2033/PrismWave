using Xunit;

// Avalonia tests share Application resources, the UI dispatcher, input devices and motion preferences.
// Serializing collections also prevents plain Facts from racing Headless initialization/disposal.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
