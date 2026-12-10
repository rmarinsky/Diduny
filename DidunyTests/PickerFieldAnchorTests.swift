import AppKit
@testable import Diduny
import Testing

struct PickerFieldAnchorTests {
    @Test("A laid-out field keeps its screen frame")
    func usesScreenFrameWhenPresent() {
        let field = NSRect(x: 120, y: 400, width: 90, height: 26)
        #expect(PickerFieldAnchorFrame.resolve(screenFrame: field, pointer: NSPoint(x: 10, y: 10)) == field)
    }

    @Test("A missing or zero field frame hangs the menu from the pointer so a click still opens it")
    func fallsBackToPointer() {
        let pointer = NSPoint(x: 500, y: 300)
        let expected = NSRect(
            x: pointer.x - PickerFieldAnchorFrame.fallbackSize.width / 2,
            y: pointer.y - PickerFieldAnchorFrame.fallbackSize.height / 2,
            width: PickerFieldAnchorFrame.fallbackSize.width,
            height: PickerFieldAnchorFrame.fallbackSize.height
        )
        #expect(PickerFieldAnchorFrame.resolve(screenFrame: nil, pointer: pointer) == expected)
        #expect(PickerFieldAnchorFrame.resolve(screenFrame: .zero, pointer: pointer) == expected)
    }
}
