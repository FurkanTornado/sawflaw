import XCTest
final class GalleryTests: XCTestCase {
  func testSyntheticGalleryLocation() throws {
    continueAfterFailure = false
    let app = XCUIApplication(bundleIdentifier: "com.sawflaw.sawflaw")
    app.launch()
    let report = app.staticTexts["Bildir"]
    XCTAssertTrue(report.waitForExistence(timeout: 20), app.debugDescription)
    app.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.93)).tap()
    let gallery = app.staticTexts["Galeriden seç"]
    XCTAssertTrue(gallery.waitForExistence(timeout: 10), app.debugDescription)
    gallery.tap()
    sleep(3)
    let cell = app.images.matching(identifier: "PXGGridLayout-Info").firstMatch
    XCTAssertTrue(cell.waitForExistence(timeout: 10), app.debugDescription)
    let close = app.buttons["Kapat"]
    if close.exists { close.tap() }
    cell.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.5)).tap()
    let use = app.staticTexts["Fotoğrafı kullan"]
    XCTAssertTrue(use.waitForExistence(timeout: 15), app.debugDescription)
    use.tap()
    let location = app.staticTexts["Konumu Doğrula"]
    XCTAssertTrue(location.waitForExistence(timeout: 10), app.debugDescription)
    location.tap()
    let exif = app.staticTexts.containing(NSPredicate(format: "label CONTAINS %@", "Fotoğrafın konumu (EXIF)")).firstMatch
    XCTAssertTrue(exif.waitForExistence(timeout: 15), app.debugDescription)
    let screenshot = XCUIScreen.main.screenshot()
    let attachment = XCTAttachment(screenshot: screenshot)
    attachment.name = "native-gallery-exif"
    attachment.lifetime = .keepAlways
    add(attachment)
  }
}
