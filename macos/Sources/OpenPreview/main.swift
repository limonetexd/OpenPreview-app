import AppKit

// The first NSDocumentController created becomes the shared one (Preview: PVDocumentController).
_ = PreviewDocumentController()
let app = NSApplication.shared
let delegate = AppDelegate()
app.delegate = delegate
_ = NSApplicationMain(CommandLine.argc, CommandLine.unsafeArgv)
