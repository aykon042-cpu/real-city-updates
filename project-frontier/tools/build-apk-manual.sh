#!/bin/bash
# Monta o APK sem Gradle (daemon nao comunica neste ambiente):
# aapt2 compile/link + javac + d8 + zip + zipalign + apksigner.
set -e
PROJ=$HOME/workspace/real-city-unity
AP=$PROJ/Builds/AndroidProject
SDK=$HOME/Unity/Hub/Editor/6000.3.31f1/Editor/Data/PlaybackEngines/AndroidPlayer/SDK
BT=$SDK/build-tools/36.0.0
JDK=$HOME/Unity/Hub/Editor/6000.3.31f1/Editor/Data/PlaybackEngines/AndroidPlayer/OpenJDK
export JAVA_HOME=$JDK
export PATH=$JDK/bin:$PATH
WORK=/tmp/apk-manual
rm -rf $WORK && mkdir -p $WORK/res-compiled $WORK/classes $WORK/dex

# Manifesto mesclado (launcher + unityLibrary)
cat > $WORK/AndroidManifest.xml <<'XML'
<?xml version="1.0" encoding="utf-8"?>
<manifest xmlns:android="http://schemas.android.com/apk/res/android"
    package="com.frontier.project"
    android:versionCode="10" android:versionName="1.0.0"
    android:installLocation="preferExternal">
  <uses-sdk android:minSdkVersion="25" android:targetSdkVersion="35" />
  <uses-permission android:name="android.permission.INTERNET" />
  <uses-permission android:name="android.permission.VIBRATE" />
  <uses-feature android:glEsVersion="0x00030000" />
  <uses-feature android:name="android.hardware.vulkan.version" android:required="false" />
  <uses-feature android:name="android.hardware.touchscreen" android:required="false" />
  <uses-feature android:name="android.hardware.touchscreen.multitouch" android:required="false" />
  <supports-screens android:smallScreens="true" android:normalScreens="true"
      android:largeScreens="true" android:xlargeScreens="true" android:anyDensity="true" />
  <application android:icon="@mipmap/app_icon" android:label="@string/app_name"
      android:appCategory="game" android:enableOnBackInvokedCallback="true"
      android:extractNativeLibs="true">
    <meta-data android:name="unity.splash-mode" android:value="0" />
    <meta-data android:name="unity.splash-enable" android:value="True" />
    <meta-data android:name="unity.launch-fullscreen" android:value="True" />
    <meta-data android:name="unity.render-outside-safearea" android:value="True" />
    <meta-data android:name="notch.config" android:value="portrait|landscape" />
    <meta-data android:name="unity.auto-report-fully-drawn" android:value="true" />
    <meta-data android:name="unity.strip-engine-code" android:value="true" />
    <meta-data android:name="unity.run-without-focus" android:value="false" />
    <meta-data android:name="unity.auto-set-game-state" android:value="true" />
    <activity android:name="com.unity3d.player.UnityPlayerActivity"
        android:configChanges="mcc|mnc|locale|touchscreen|keyboard|keyboardHidden|navigation|orientation|screenLayout|uiMode|screenSize|smallestScreenSize|fontScale|layoutDirection|density"
        android:enabled="true" android:exported="true" android:hardwareAccelerated="false"
        android:launchMode="singleTask" android:resizeableActivity="false"
        android:screenOrientation="landscape" android:theme="@style/UnityThemeSelector">
      <intent-filter>
        <category android:name="android.intent.category.LAUNCHER" />
        <action android:name="android.intent.action.MAIN" />
      </intent-filter>
      <meta-data android:name="unityplayer.UnityActivity" android:value="true" />
      <meta-data android:name="notch_support" android:value="true" />
      <layout android:minHeight="300px" android:minWidth="400px" />
    </activity>
  </application>
</manifest>
XML

$BT/aapt2 compile --dir $AP/unityLibrary/src/main/res -o $WORK/res-compiled/unity.zip
$BT/aapt2 compile --dir $AP/launcher/src/main/res -o $WORK/res-compiled/launcher.zip
$BT/aapt2 link -o $WORK/base.apk \
  -I $SDK/platforms/android-35/android.jar \
  --manifest $WORK/AndroidManifest.xml \
  -A $AP/unityLibrary/src/main/assets \
  --java $WORK/gen \
  $WORK/res-compiled/unity.zip $WORK/res-compiled/launcher.zip

# Java: UnityPlayerActivity + R gerado, contra unity-classes.jar
find $AP/unityLibrary/src/main/java $WORK/gen -name "*.java" > $WORK/sources.txt
$JDK/bin/javac -source 8 -target 8 -bootclasspath $SDK/platforms/android-35/android.jar \
  -cp $AP/unityLibrary/libs/unity-classes.jar \
  -d $WORK/classes @$WORK/sources.txt

# Dex
$BT/d8 --release --min-api 25 --lib $SDK/platforms/android-35/android.jar \
  --output $WORK/dex $WORK/classes/com/unity3d/player/*.class \
  $AP/unityLibrary/libs/unity-classes.jar

# Empacota: base.apk + classes.dex + libs nativas arm64
cd $WORK && cp base.apk unsigned.apk
zip -q unsigned.apk -j dex/classes.dex
mkdir -p lib/arm64-v8a
cp $AP/unityLibrary/src/main/jniLibs/arm64-v8a/libunity.so \
   $AP/unityLibrary/src/main/jniLibs/arm64-v8a/libmain.so \
   $AP/unityLibrary/src/main/jniLibs/arm64-v8a/libil2cpp.so \
   $AP/unityLibrary/src/main/jniLibs/arm64-v8a/lib_burst_generated.so \
   lib/arm64-v8a/ 2>/dev/null || \
cp $AP/unityLibrary/src/main/jniLibs/arm64-v8a/*.so lib/arm64-v8a/
zip -q -0 unsigned.apk lib/arm64-v8a/*.so

$BT/zipalign -f -p 4 unsigned.apk aligned.apk

# Assinatura debug (mesma chave do projeto Godot, se existir)
KS=$HOME/workspace/tools/debug.keystore
if [ ! -f $KS ]; then
  $JDK/bin/keytool -genkeypair -keystore $KS -storepass android -keypass android \
    -alias androiddebugkey -keyalg RSA -keysize 2048 -validity 10000 \
    -dname "CN=Android Debug,O=Android,C=US"
fi
mkdir -p $PROJ/Builds
$BT/apksigner sign --ks $KS --ks-pass pass:android --key-pass pass:android \
  --out $PROJ/Builds/project-frontier.apk aligned.apk
$BT/apksigner verify --print-certs $PROJ/Builds/project-frontier.apk | head -3
ls -la $PROJ/Builds/project-frontier.apk
echo APK_MANUAL_OK
