# 2026-11-28 (номер детали по фото, google_mlkit_text_recognition): пакет ссылается на распознаватели китайского, деванагари, японского и
# корейского (compileOnly — в APK их нет, нужна только латиница). Без этих строк R8 в выпускной сборке падает «Missing class».
# Файл подхватывает плагин Flutter сам (proguard-rules.pro модуля app), build.gradle.kts не менялся.
-dontwarn com.google.mlkit.vision.text.chinese.**
-dontwarn com.google.mlkit.vision.text.devanagari.**
-dontwarn com.google.mlkit.vision.text.japanese.**
-dontwarn com.google.mlkit.vision.text.korean.**
