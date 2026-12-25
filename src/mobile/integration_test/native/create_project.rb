require 'xcodeproj'
dir = ENV.fetch('SAWFLAW_NATIVE_CHECK_DIR')
project = Xcodeproj::Project.new("#{dir}/NativeCheck.xcodeproj")
app = project.new_target(:application, 'NativeHost', :ios, '15.0')
test = project.new_target(:ui_test_bundle, 'NativeCheckTests', :ios, '15.0')
app.add_file_references([project.main_group.new_file('Host.swift')])
test.add_file_references([project.main_group.new_file('GalleryTests.swift')])
test.add_file_references([project.main_group.new_file('LifecycleTests.swift'), project.main_group.new_file('TestConfig.swift')])
[app,test].each do |target|
  target.build_configurations.each do |config|
    config.build_settings['SWIFT_VERSION'] = '5.0'
    config.build_settings['GENERATE_INFOPLIST_FILE'] = 'YES'
    config.build_settings['CODE_SIGNING_ALLOWED'] = 'NO'
    config.build_settings['PRODUCT_BUNDLE_IDENTIFIER'] = target == app ? 'test.sawflaw.nativehost' : 'test.sawflaw.nativecheck'
    config.build_settings['IPHONEOS_DEPLOYMENT_TARGET'] = '15.0'
    config.build_settings['TARGETED_DEVICE_FAMILY'] = '1'
    config.build_settings['TEST_TARGET_NAME'] = 'NativeHost' if target == test
  end
end
test.add_dependency(app)
project.save
scheme = Xcodeproj::XCScheme.new
scheme.add_build_target(app)
scheme.add_test_target(test)
scheme.save_as(project.path, 'NativeCheck', true)
