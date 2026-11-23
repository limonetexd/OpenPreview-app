#!/usr/bin/env python3
"""Writes Info.plist for OpenPreview. Document roles mirror Preview's CFBundleDocumentTypes (reference/current/document-types.json)."""
import plistlib, sys
editor_images = ["public.jpeg", "public.png", "public.tiff", "com.microsoft.bmp", "com.compuserve.gif", "com.truevision.tga-image",
                 "com.sgi.sgi-image", "com.apple.icns", "public.jpeg-2000", "public.heic"]
viewer_images = ["public.camera-raw-image", "public.heif", "public.heics", "public.avif", "public.avci", "public.pbm", "public.pvr",
                 "org.khronos.astc", "org.khronos.ktx", "org.webmproject.webp", "com.google.webp", "com.microsoft.dds",
                 "public.xbitmap-image", "com.ilm.openexr-image", "public.jpeg-xl", "com.microsoft.ico", "com.adobe.photoshop-image",
                 "com.apple.macpaint-image", "com.kodak.flashpix-image", "public.fax", "public.radiance", "public.mpo-image", "public.image"]
info = {
    "CFBundleName": "OpenPreview", "CFBundleDisplayName": "OpenPreview", "CFBundleExecutable": "OpenPreview",
    "CFBundleIdentifier": "com.openpreview.app", "CFBundlePackageType": "APPL", "CFBundleShortVersionString": "1.0",
    "CFBundleVersion": "1", "LSMinimumSystemVersion": "14.0", "NSPrincipalClass": "NSApplication",
    "NSHighResolutionCapable": True, "NSSupportsSuddenTermination": True, "NSSupportsAutomaticTermination": True,
    "LSApplicationCategoryType": "public.app-category.productivity",
    "CFBundleDocumentTypes": [
        {"CFBundleTypeName": "PDF document", "CFBundleTypeRole": "Editor", "LSHandlerRank": "Alternate",
         "LSItemContentTypes": ["com.adobe.pdf"], "NSDocumentClass": "OPPDFDocument"},
        {"CFBundleTypeName": "Image", "CFBundleTypeRole": "Editor", "LSHandlerRank": "Alternate",
         "LSItemContentTypes": editor_images, "NSDocumentClass": "OPImageDocument"},
        {"CFBundleTypeName": "Image (view only)", "CFBundleTypeRole": "Viewer", "LSHandlerRank": "Alternate",
         "LSItemContentTypes": viewer_images, "NSDocumentClass": "OPImageDocument"},
    ],
    "NSServices": [],
}
with open(sys.argv[1], "wb") as f:
    plistlib.dump(info, f)
