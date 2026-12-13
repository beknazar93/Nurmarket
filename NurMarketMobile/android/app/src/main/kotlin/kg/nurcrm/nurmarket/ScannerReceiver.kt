package kg.nurcrm.nurmarket

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.Build

// 2026-12-13 (мобилка, режим кассы для терминалов, пакет В): приём рассылок встроенного сканера POS-терминала.
// Те же 13 действий, поля и правила чтения кода, что в кассе ПК (NurMarketKassa.Android/Platform/AndroidHardwareScanner.cs):
// Sunmi com.sunmi.scanner.ACTION_DATA_CODE_RECEIVED (поле data), iMin, Urovo, Newland, iData, Seuic, ZKC и их аналоги.
// Приёмник регистрируется динамически (attach) при входе в режим кассы и снимается (detach) при выходе.
// Совместим с API 24: RECEIVER_EXPORTED — только с Android 13.
class ScannerReceiver(
    /// Код пришёл (уже без управляющих символов, не длиннее 128 знаков). Вызывается в главном потоке.
    private val onCode: (code: String, brand: String) -> Unit,
    /// Приложение на экране? Свёрнутая касса чужие сканы не принимает (аудит ПК №3, А3-07).
    private val isActive: () -> Boolean = { true },
) : BroadcastReceiver() {
    private var attached = false

    override fun onReceive(context: Context?, intent: Intent?) {
        val action = intent?.action ?: return
        if (!isActive()) return
        val code = readCode(intent) ?: return
        if (code.isEmpty() || code.length > MAX_LENGTH) return
        onCode(code, ACTIONS[action] ?: action)
    }

    fun attach(context: Context) {
        if (attached) return
        val filter = IntentFilter()
        for (action in ACTIONS.keys) filter.addAction(action)
        // Рассылки приходят от службы сканера (другое приложение) — получатель должен быть «открытым».
        if (Build.VERSION.SDK_INT >= 33) {
            context.registerReceiver(this, filter, Context.RECEIVER_EXPORTED)
        } else {
            context.registerReceiver(this, filter)
        }
        attached = true
    }

    fun detach(context: Context) {
        if (!attached) return
        attached = false
        try {
            context.unregisterReceiver(this)
        } catch (_: IllegalArgumentException) {
            // уже снят
        }
    }

    companion object {
        const val MAX_LENGTH = 128

        /// Действие рассылки → марка (для журнала).
        val ACTIONS: Map<String, String> = linkedMapOf(
            "com.sunmi.scanner.ACTION_DATA_CODE_RECEIVED" to "Sunmi",
            "com.imin.scanner.api.RESULT_ACTION" to "iMin",
            "android.intent.ACTION_DECODE_DATA" to "Urovo",
            "urovo.rcv.message" to "Urovo",
            "nlscan.action.SCANNER_RESULT" to "Newland",
            "android.intent.action.SCANRESULT" to "iData",
            "scan.rcv.message" to "scan.rcv.message",
            "com.scanner.broadcast" to "com.scanner.broadcast",
            "com.android.server.scannerservice.broadcast" to "Seuic",
            "com.android.scanservice.scancontext" to "scancontext",
            "com.barcode.sendBroadcast" to "sendBroadcast",
            "com.zkc.scancode" to "ZKC",
            "android.intent.action.DECODE_DATA" to "DECODE_DATA",
        )

        /// Поля с кодом строкой — в порядке, в каком их обычно присылают.
        private val STRING_EXTRAS = arrayOf(
            "data", "barcode_string", "barcodeString", "SCAN_BARCODE1", "value", "decode_data_str", "decode_data",
            "scannerdata", "Scan_context", "code", "BARCODE", "barcode", "barCode", "result", "text",
        )

        /// Поля с кодом байтами (часто вместе с "length").
        private val BYTE_EXTRAS = arrayOf("source_byte", "barocode", "barcode", "decode_data", "data")

        /// Код из рассылки: сначала строковые поля, потом байтовые (UTF-8, с учётом "length").
        fun readCode(intent: Intent): String? {
            // Newland: при неудачном скане SCAN_STATE = "fail".
            if ("fail".equals(safeString(intent, "SCAN_STATE"), ignoreCase = true)) return null
            for (key in STRING_EXTRAS) {
                val text = safeString(intent, key)
                if (!text.isNullOrBlank()) return clean(text)
            }
            val length = intent.getIntExtra("length", -1)
            for (key in BYTE_EXTRAS) {
                val bytes = try {
                    intent.getByteArrayExtra(key)
                } catch (_: Exception) {
                    null // в поле не байты
                }
                if (bytes != null && bytes.isNotEmpty()) {
                    val count = if (length > 0 && length <= bytes.size) length else bytes.size
                    val text = String(bytes, 0, count, Charsets.UTF_8)
                    if (text.isNotBlank()) return clean(text)
                }
            }
            return null
        }

        private fun safeString(intent: Intent, key: String): String? = try {
            intent.getStringExtra(key)
        } catch (_: Exception) {
            null // в поле не строка
        }

        /// Без перевода строки и управляющих символов (некоторые сканеры дописывают \r\n или префикс AIM).
        private fun clean(text: String): String = text.filter { !Character.isISOControl(it) }.trim()
    }
}
