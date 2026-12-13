package kg.nurcrm.nurmarket

import android.Manifest
import android.app.Activity
import android.content.ActivityNotFoundException
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.provider.Settings
import io.flutter.plugin.common.BinaryMessenger
import io.flutter.plugin.common.MethodCall
import io.flutter.plugin.common.MethodChannel
import io.flutter.view.TextureRegistry

// 2026-12-13 («Скан sunmi не работает», T2 Mini): канал kg.nurcrm.nurmarket/sunmicam — управление камерой-сканером [SunmiCameraScanner] и запасной путь
// через штатный экран Sunmi (Intent "com.summi.scan" в пакете com.sunmi.sunmiqrcodescanner, ответ — список {TYPE, VALUE}).
// Прочитанные коды уходят в Dart по уже существующему каналу сканера (kg.nurcrm.nurmarket/scanner), отдельной дорожки нет.
class SunmiScanBridge(
    private val activity: Activity,
    messenger: BinaryMessenger,
    textures: TextureRegistry,
    /// Код из кадра (главный поток) → событие сканера с пометкой raw (правила двух кадров — в Dart).
    onRead: (code: String, format: Int) -> Unit,
) {
    val camera = SunmiCameraScanner(activity, textures, onRead)
    private var pendingScan: MethodChannel.Result? = null
    private var permissionAsked = false

    init {
        MethodChannel(messenger, CHANNEL).setMethodCallHandler { call, result ->
            try {
                handle(call, result)
            } catch (e: Exception) {
                result.error("sunmicam", e.message, null)
            }
        }
    }

    private fun handle(call: MethodCall, result: MethodChannel.Result) {
        when (call.method) {
            "info" -> result.success(
                mapOf(
                    "manufacturer" to (Build.MANUFACTURER ?: ""),
                    "model" to (Build.MODEL ?: ""),
                    "sdk" to Build.VERSION.SDK_INT,
                    "cameraFeature" to activity.packageManager.hasSystemFeature(PackageManager.FEATURE_CAMERA_ANY),
                    "permission" to camera.permissionGranted(),
                    "cameras" to camera.cameras(),
                    "sunmiScanner" to hasSunmiScanner(),
                ),
            )
            "start" -> {
                camera.start(call.argument<Int>("cameraId") ?: -1, call.argument<Boolean>("mirror") == true)
                askPermission()
                result.success(null)
            }
            "stop" -> {
                camera.stop()
                result.success(null)
            }
            "hold" -> {
                camera.hold(call.argument<Boolean>("on") == true)
                result.success(null)
            }
            "status" -> result.success(camera.status())
            "requestPermission" -> {
                permissionAsked = false
                askPermission()
                result.success(camera.permissionGranted())
            }
            "appSettings" -> {
                activity.startActivity(
                    Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:${activity.packageName}")).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
                )
                result.success(null)
            }
            "attachPreview" -> result.success(camera.attachPreview())
            "detachPreview" -> {
                camera.detachPreview()
                result.success(null)
            }
            "scanActivity" -> startSunmiScreen(result)
            else -> result.notImplemented()
        }
    }

    /// Разрешение на камеру спрашиваем один раз за запуск сканера (повторно — по «requestPermission»).
    private fun askPermission() {
        if (camera.permissionGranted() || permissionAsked || Build.VERSION.SDK_INT < Build.VERSION_CODES.M) return
        permissionAsked = true
        activity.requestPermissions(arrayOf(Manifest.permission.CAMERA), REQ_CAMERA)
    }

    private fun hasSunmiScanner(): Boolean = try {
        activity.packageManager.getPackageInfo(SUNMI_SCANNER_PACKAGE, 0)
        true
    } catch (_: Exception) {
        false
    }

    /// Запасной путь: штатный экран сканера Sunmi. Пока он открыт, наше приложение на паузе — камера отпускается сама.
    private fun startSunmiScreen(result: MethodChannel.Result) {
        if (pendingScan != null) {
            result.error("busy", null, null)
            return
        }
        val intent = Intent("com.summi.scan").setPackage(SUNMI_SCANNER_PACKAGE)
            .putExtra("CURRENT_PPI", 0x0003)
            .putExtra("PLAY_SOUND", true)
            .putExtra("PLAY_VIBRATE", false)
            .putExtra("IDENTIFY_MORE_CODE", false)
            .putExtra("IS_SHOW_SETTING", false)
            .putExtra("IS_SHOW_ALBUM", false)
            .putExtra("IDENTIFY_INVERSE", true)
        try {
            pendingScan = result
            @Suppress("DEPRECATION")
            activity.startActivityForResult(intent, REQ_SUNMI_SCAN)
        } catch (_: ActivityNotFoundException) {
            pendingScan = null
            result.error("noSunmiScanner", null, null)
        }
    }

    fun onResume() = camera.setForeground(true)

    fun onPause() = camera.setForeground(false)

    fun onDestroy() = camera.release()

    fun onPermissionResult(requestCode: Int): Boolean {
        if (requestCode != REQ_CAMERA) return false
        camera.permissionChanged()
        return true
    }

    fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?): Boolean {
        if (requestCode != REQ_SUNMI_SCAN) return false
        val r = pendingScan
        pendingScan = null
        if (r == null) return true
        if (resultCode != Activity.RESULT_OK || data == null) {
            r.success(emptyList<Any>())
            return true
        }
        val out = ArrayList<Map<String, String>>()
        try {
            @Suppress("DEPRECATION")
            val list = data.getSerializableExtra("data") as? List<*>
            list?.forEach { item ->
                val m = item as? Map<*, *> ?: return@forEach
                val value = m["VALUE"]?.toString()?.trim().orEmpty()
                if (value.isNotEmpty() && value.length <= ScannerReceiver.MAX_LENGTH) out.add(mapOf("type" to (m["TYPE"]?.toString() ?: ""), "value" to value))
            }
        } catch (_: Exception) {
            // ответ в неожиданном виде — как «ничего не прочитано»
        }
        r.success(out)
        return true
    }

    companion object {
        const val CHANNEL = "kg.nurcrm.nurmarket/sunmicam"
        private const val SUNMI_SCANNER_PACKAGE = "com.sunmi.sunmiqrcodescanner"
        private const val REQ_CAMERA = 7201
        private const val REQ_SUNMI_SCAN = 7202
    }
}
