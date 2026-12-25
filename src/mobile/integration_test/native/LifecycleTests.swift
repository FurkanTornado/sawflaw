import XCTest

final class LifecycleTests: XCTestCase {
  func testSecureSessionAndInboxAfterProcessRestart() throws {
    guard !TestConfig.email.isEmpty else { throw XCTSkip("Lifecycle test requires temporary API") }
    continueAfterFailure = false
    let app = XCUIApplication(bundleIdentifier: "com.sawflaw.sawflaw")
    defer { app.terminate() }
    app.launch()
    XCTAssertTrue(app.staticTexts["Yakınındaki yol bildirimleri"].waitForExistence(timeout: 20))
    let notification = app.staticTexts.matching(NSPredicate(format: "label BEGINSWITH %@", "Analiz sonucu")).firstMatch
    app.coordinate(withNormalizedOffset: CGVector(dx: 0.7, dy: 0.93)).tap()
    XCTAssertTrue(notification.waitForExistence(timeout: 20), app.debugDescription)
    app.terminate()
    app.launch()
    XCTAssertTrue(app.staticTexts["Yakınındaki yol bildirimleri"].waitForExistence(timeout: 20))
    app.coordinate(withNormalizedOffset: CGVector(dx: 0.7, dy: 0.93)).tap()
    XCTAssertTrue(notification.waitForExistence(timeout: 20), app.debugDescription)
    XCTAssertFalse(app.staticTexts["Yönetim"].exists)
    let attachment = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
    attachment.name = "process-reopened-inbox"
    attachment.lifetime = .keepAlways
    add(attachment)
  }
}
