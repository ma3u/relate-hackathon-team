#include <jni.h>
#include <math.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "relate.h"

static jclass cls_ArrayList = NULL;
static jmethodID mid_ArrayList_init = NULL;
static jmethodID mid_ArrayList_add = NULL;

static jclass cls_LinkedHashMap = NULL;
static jmethodID mid_LinkedHashMap_init = NULL;
static jmethodID mid_LinkedHashMap_put = NULL;

static jclass cls_Boolean = NULL;
static jmethodID mid_Boolean_valueOf = NULL;

static jclass cls_Long = NULL;
static jmethodID mid_Long_valueOf = NULL;

static jclass cls_Double = NULL;
static jmethodID mid_Double_valueOf = NULL;

static jclass cls_RelateException = NULL;

static void throw_relate_json(JNIEnv *env, const char *fallback_what, const char *err_json) {
    if ((*env)->ExceptionCheck(env)) {
        return;
    }
    if (cls_RelateException != NULL) {
        jclass local_cls = (*env)->FindClass(env, "red/mabu/klarbefund/relate/RelateNativeBridgeException");
        const char *msg = (err_json != NULL && err_json[0] != '\0') ? err_json : fallback_what;
        if (local_cls != NULL) {
            (*env)->ThrowNew(env, local_cls, msg);
            (*env)->DeleteLocalRef(env, local_cls);
            return;
        }
    }
    jclass rt = (*env)->FindClass(env, "java/lang/RuntimeException");
    if (rt != NULL) {
        (*env)->ThrowNew(env, rt, (err_json != NULL) ? err_json : fallback_what);
        (*env)->DeleteLocalRef(env, rt);
    }
}

static void throw_and_free_error(JNIEnv *env, const char *what, char *err_json) {
    throw_relate_json(env, what, err_json);
    if (err_json != NULL) {
        relate_free_string(err_json);
    }
}

/* Converts arbitrary UTF-8 (including 4-byte code points) cleanly to Java UTF-16 jstring. */
static jstring utf8_bytes_to_jstring(JNIEnv *env, const char *bytes, size_t len) {
    if (bytes == NULL) {
        return NULL;
    }
    if (len == 0) {
        return (*env)->NewString(env, (const jchar *)L"", 0);
    }

    size_t max_u16 = len * 2;
    jchar *u16 = (jchar *)malloc(max_u16 * sizeof(jchar));
    if (u16 == NULL) {
        return NULL;
    }

    size_t out_idx = 0;
    size_t i = 0;
    const unsigned char *s = (const unsigned char *)bytes;
    while (i < len) {
        uint32_t cp = 0xFFFD;
        unsigned char c = s[i];
        if (c < 0x80) {
            cp = c;
            i += 1;
        } else if ((c & 0xE0) == 0xC0 && i + 1 < len && (s[i + 1] & 0xC0) == 0x80) {
            cp = ((uint32_t)(c & 0x1F) << 6) | (uint32_t)(s[i + 1] & 0x3F);
            if (cp < 0x80) cp = 0xFFFD;
            i += 2;
        } else if ((c & 0xF0) == 0xE0 && i + 2 < len && (s[i + 1] & 0xC0) == 0x80 && (s[i + 2] & 0xC0) == 0x80) {
            cp = ((uint32_t)(c & 0x0F) << 12) | ((uint32_t)(s[i + 1] & 0x3F) << 6) | (uint32_t)(s[i + 2] & 0x3F);
            if (cp < 0x800 || (cp >= 0xD800 && cp <= 0xDFFF)) cp = 0xFFFD;
            i += 3;
        } else if ((c & 0xF8) == 0xF0 && i + 3 < len && (s[i + 1] & 0xC0) == 0x80 && (s[i + 2] & 0xC0) == 0x80 && (s[i + 3] & 0xC0) == 0x80) {
            cp = ((uint32_t)(c & 0x07) << 18) | ((uint32_t)(s[i + 1] & 0x3F) << 12) | ((uint32_t)(s[i + 2] & 0x3F) << 6) | (uint32_t)(s[i + 3] & 0x3F);
            if (cp < 0x10000 || cp > 0x10FFFF) cp = 0xFFFD;
            i += 4;
        } else {
            cp = 0xFFFD;
            i += 1;
        }

        if (cp <= 0xFFFF) {
            u16[out_idx++] = (jchar)cp;
        } else {
            cp -= 0x10000;
            u16[out_idx++] = (jchar)(0xD800 + (cp >> 10));
            u16[out_idx++] = (jchar)(0xDC00 + (cp & 0x3FF));
        }
    }

    jstring res = (*env)->NewString(env, u16, (jsize)out_idx);
    free(u16);
    return res;
}

static jstring cstr_to_jstring(JNIEnv *env, const char *s) {
    if (s == NULL) {
        return NULL;
    }
    return utf8_bytes_to_jstring(env, s, strlen(s));
}

static jobject convert_value(JNIEnv *env, relate_value v, int depth);

static jobject convert_map_entries(JNIEnv *env, relate_value v, jobject map, int depth) {
    long long n = relate_value_map_len(v);
    for (long long i = 0; i < n; i++) {
        size_t klen = 0;
        const char *key = relate_value_map_key(v, i, &klen);
        if (key == NULL) continue;
        jstring jkey = utf8_bytes_to_jstring(env, key, klen);
        relate_value child = relate_value_map_get(v, key);
        jobject jval = convert_value(env, child, depth + 1);
        if ((*env)->ExceptionCheck(env)) {
            (*env)->DeleteLocalRef(env, jkey);
            if (jval != NULL) (*env)->DeleteLocalRef(env, jval);
            return NULL;
        }
        jobject prev = (*env)->CallObjectMethod(env, map, mid_LinkedHashMap_put, jkey, jval);
        if (prev != NULL) (*env)->DeleteLocalRef(env, prev);
        (*env)->DeleteLocalRef(env, jkey);
        if (jval != NULL) (*env)->DeleteLocalRef(env, jval);
    }
    return map;
}

static jobject convert_value(JNIEnv *env, relate_value v, int depth) {
    if (v == NULL || depth > 64) {
        return NULL;
    }
    int kind = relate_value_kind(v);
    switch (kind) {
        case RELATE_V_NULL:
            return NULL;

        case RELATE_V_BOOL: {
            uint8_t b = 0;
            if (relate_value_bool(v, &b) != RELATE_OK) return NULL;
            return (*env)->CallStaticObjectMethod(env, cls_Boolean, mid_Boolean_valueOf, b ? JNI_TRUE : JNI_FALSE);
        }

        case RELATE_V_INT: {
            int64_t x = 0;
            if (relate_value_int(v, &x) != RELATE_OK) return NULL;
            return (*env)->CallStaticObjectMethod(env, cls_Long, mid_Long_valueOf, (jlong)x);
        }

        case RELATE_V_FLOAT: {
            double d = 0.0;
            if (relate_value_float(v, &d) != RELATE_OK) return NULL;
            return (*env)->CallStaticObjectMethod(env, cls_Double, mid_Double_valueOf, (jdouble)d);
        }

        case RELATE_V_STRING: {
            size_t len = 0;
            const char *s = relate_value_string(v, &len);
            return utf8_bytes_to_jstring(env, s, len);
        }

        case RELATE_V_LIST:
        case RELATE_V_PATH: {
            long long n = relate_value_list_len(v);
            jint cap = n > 0 ? (jint)n : 0;
            jobject list = (*env)->NewObject(env, cls_ArrayList, mid_ArrayList_init, cap);
            if (list == NULL) return NULL;
            for (long long i = 0; i < n; i++) {
                relate_value item = relate_value_list_get(v, i);
                jobject jitem = convert_value(env, item, depth + 1);
                if ((*env)->ExceptionCheck(env)) {
                    if (jitem != NULL) (*env)->DeleteLocalRef(env, jitem);
                    (*env)->DeleteLocalRef(env, list);
                    return NULL;
                }
                (*env)->CallBooleanMethod(env, list, mid_ArrayList_add, jitem);
                if (jitem != NULL) (*env)->DeleteLocalRef(env, jitem);
            }
            return list;
        }

        case RELATE_V_MAP: {
            jobject map = (*env)->NewObject(env, cls_LinkedHashMap, mid_LinkedHashMap_init);
            if (map == NULL) return NULL;
            return convert_map_entries(env, v, map, depth);
        }

        case RELATE_V_NODE: {
            jobject map = (*env)->NewObject(env, cls_LinkedHashMap, mid_LinkedHashMap_init);
            if (map == NULL) return NULL;
            convert_map_entries(env, v, map, depth);
            if ((*env)->ExceptionCheck(env)) {
                (*env)->DeleteLocalRef(env, map);
                return NULL;
            }
            const char *eid = relate_value_element_id(v);
            if (eid != NULL) {
                jstring k = cstr_to_jstring(env, "_elementId");
                jstring val = cstr_to_jstring(env, eid);
                jobject prev = (*env)->CallObjectMethod(env, map, mid_LinkedHashMap_put, k, val);
                if (prev != NULL) (*env)->DeleteLocalRef(env, prev);
                (*env)->DeleteLocalRef(env, k);
                (*env)->DeleteLocalRef(env, val);
            }
            long long ln = relate_value_list_len(v);
            jobject labels = (*env)->NewObject(env, cls_ArrayList, mid_ArrayList_init, ln > 0 ? (jint)ln : 0);
            for (long long i = 0; i < ln; i++) {
                relate_value lv = relate_value_list_get(v, i);
                size_t llen = 0;
                const char *ls = relate_value_string(lv, &llen);
                jstring jlbl = utf8_bytes_to_jstring(env, ls, llen);
                (*env)->CallBooleanMethod(env, labels, mid_ArrayList_add, jlbl);
                if (jlbl != NULL) (*env)->DeleteLocalRef(env, jlbl);
            }
            jstring lk = cstr_to_jstring(env, "_labels");
            jobject prev = (*env)->CallObjectMethod(env, map, mid_LinkedHashMap_put, lk, labels);
            if (prev != NULL) (*env)->DeleteLocalRef(env, prev);
            (*env)->DeleteLocalRef(env, lk);
            (*env)->DeleteLocalRef(env, labels);
            return map;
        }

        case RELATE_V_RELATIONSHIP: {
            jobject map = (*env)->NewObject(env, cls_LinkedHashMap, mid_LinkedHashMap_init);
            if (map == NULL) return NULL;
            convert_map_entries(env, v, map, depth);
            if ((*env)->ExceptionCheck(env)) {
                (*env)->DeleteLocalRef(env, map);
                return NULL;
            }
            size_t tlen = 0;
            const char *rtype = relate_value_string(v, &tlen);
            if (rtype != NULL) {
                jstring k = cstr_to_jstring(env, "_type");
                jstring val = utf8_bytes_to_jstring(env, rtype, tlen);
                jobject prev = (*env)->CallObjectMethod(env, map, mid_LinkedHashMap_put, k, val);
                if (prev != NULL) (*env)->DeleteLocalRef(env, prev);
                (*env)->DeleteLocalRef(env, k);
                (*env)->DeleteLocalRef(env, val);
            }
            const char *eid = relate_value_element_id(v);
            if (eid != NULL) {
                jstring k = cstr_to_jstring(env, "_elementId");
                jstring val = cstr_to_jstring(env, eid);
                jobject prev = (*env)->CallObjectMethod(env, map, mid_LinkedHashMap_put, k, val);
                if (prev != NULL) (*env)->DeleteLocalRef(env, prev);
                (*env)->DeleteLocalRef(env, k);
                (*env)->DeleteLocalRef(env, val);
            }
            return map;
        }

        case RELATE_V_DATE: {
            int64_t yr = 0, mo = 0, da = 0;
            relate_value_year(v, &yr);
            relate_value_month(v, &mo);
            relate_value_day(v, &da);
            char buf[32];
            snprintf(buf, sizeof(buf), "%04lld-%02lld-%02lld", (long long)yr, (long long)mo, (long long)da);
            return cstr_to_jstring(env, buf);
        }

        case RELATE_V_DATETIME:
        case RELATE_V_LOCAL_DATETIME: {
            int64_t yr = 0, mo = 0, da = 0, hr = 0, mi = 0, se = 0, ns = 0, off = 0;
            relate_value_year(v, &yr);
            relate_value_month(v, &mo);
            relate_value_day(v, &da);
            relate_value_hour(v, &hr);
            relate_value_minute(v, &mi);
            relate_value_second(v, &se);
            relate_value_nanosecond(v, &ns);
            char buf[64];
            if (kind == RELATE_V_DATETIME && relate_value_offset_seconds(v, &off) == RELATE_OK) {
                if (off == 0) {
                    snprintf(buf, sizeof(buf), "%04lld-%02lld-%02lldT%02lld:%02lld:%02lldZ",
                             (long long)yr, (long long)mo, (long long)da,
                             (long long)hr, (long long)mi, (long long)se);
                } else {
                    long long abs_off = off < 0 ? -off : off;
                    char sign = off < 0 ? '-' : '+';
                    snprintf(buf, sizeof(buf), "%04lld-%02lld-%02lldT%02lld:%02lld:%02lld%c%02lld:%02lld",
                             (long long)yr, (long long)mo, (long long)da,
                             (long long)hr, (long long)mi, (long long)se,
                             sign, abs_off / 3600, (abs_off % 3600) / 60);
                }
            } else {
                snprintf(buf, sizeof(buf), "%04lld-%02lld-%02lldT%02lld:%02lld:%02lld",
                         (long long)yr, (long long)mo, (long long)da,
                         (long long)hr, (long long)mi, (long long)se);
            }
            return cstr_to_jstring(env, buf);
        }

        case RELATE_V_TIME:
        case RELATE_V_LOCAL_TIME: {
            int64_t hr = 0, mi = 0, se = 0;
            relate_value_hour(v, &hr);
            relate_value_minute(v, &mi);
            relate_value_second(v, &se);
            char buf[32];
            snprintf(buf, sizeof(buf), "%02lld:%02lld:%02lld", (long long)hr, (long long)mi, (long long)se);
            return cstr_to_jstring(env, buf);
        }

        default:
            return NULL;
    }
}

JNIEXPORT jint JNICALL JNI_OnLoad(JavaVM *vm, void *reserved) {
    (void)reserved;
    JNIEnv *env = NULL;
    if ((*vm)->GetEnv(vm, (void **)&env, JNI_VERSION_1_6) != JNI_OK) {
        return JNI_ERR;
    }

    jclass al = (*env)->FindClass(env, "java/util/ArrayList");
    jclass lhm = (*env)->FindClass(env, "java/util/LinkedHashMap");
    jclass b = (*env)->FindClass(env, "java/lang/Boolean");
    jclass l = (*env)->FindClass(env, "java/lang/Long");
    jclass d = (*env)->FindClass(env, "java/lang/Double");
    jclass rex = (*env)->FindClass(env, "red/mabu/klarbefund/relate/RelateNativeBridgeException");
    if (!al || !lhm || !b || !l || !d || !rex) {
        return JNI_ERR;
    }

    cls_ArrayList = (jclass)(*env)->NewGlobalRef(env, al);
    cls_LinkedHashMap = (jclass)(*env)->NewGlobalRef(env, lhm);
    cls_Boolean = (jclass)(*env)->NewGlobalRef(env, b);
    cls_Long = (jclass)(*env)->NewGlobalRef(env, l);
    cls_Double = (jclass)(*env)->NewGlobalRef(env, d);
    cls_RelateException = (jclass)(*env)->NewGlobalRef(env, rex);

    mid_ArrayList_init = (*env)->GetMethodID(env, cls_ArrayList, "<init>", "(I)V");
    mid_ArrayList_add = (*env)->GetMethodID(env, cls_ArrayList, "add", "(Ljava/lang/Object;)Z");

    mid_LinkedHashMap_init = (*env)->GetMethodID(env, cls_LinkedHashMap, "<init>", "()V");
    mid_LinkedHashMap_put = (*env)->GetMethodID(env, cls_LinkedHashMap, "put", "(Ljava/lang/Object;Ljava/lang/Object;)Ljava/lang/Object;");

    mid_Boolean_valueOf = (*env)->GetStaticMethodID(env, cls_Boolean, "valueOf", "(Z)Ljava/lang/Boolean;");
    mid_Long_valueOf = (*env)->GetStaticMethodID(env, cls_Long, "valueOf", "(J)Ljava/lang/Long;");
    mid_Double_valueOf = (*env)->GetStaticMethodID(env, cls_Double, "valueOf", "(D)Ljava/lang/Double;");

    return JNI_VERSION_1_6;
}

JNIEXPORT jint JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_abiVersion(JNIEnv *env, jclass clazz) {
    (void)env;
    (void)clazz;
    return (jint)relate_abi_version();
}

JNIEXPORT jlong JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_openDatabase(JNIEnv *env, jclass clazz, jstring uri, jboolean readOnly) {
    (void)clazz;
    if (uri == NULL) {
        throw_relate_json(env, "uri is null", NULL);
        return 0;
    }
    const char *c_uri = (*env)->GetStringUTFChars(env, uri, NULL);
    if (c_uri == NULL) return 0;

    relate_database db = NULL;
    char *err = NULL;
    relate_status st = readOnly ? relate_database_open_read_only(c_uri, &db, &err)
                                : relate_database_open(c_uri, &db, &err);
    (*env)->ReleaseStringUTFChars(env, uri, c_uri);

    if (st != RELATE_OK || db == NULL) {
        throw_and_free_error(env, readOnly ? "relate_database_open_read_only" : "relate_database_open", err);
        return 0;
    }
    if (err != NULL) relate_free_string(err);
    return (jlong)(intptr_t)db;
}

JNIEXPORT void JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_closeDatabase(JNIEnv *env, jclass clazz, jlong dbHandle) {
    (void)env;
    (void)clazz;
    relate_database db = (relate_database)(intptr_t)dbHandle;
    if (db != NULL) {
        relate_database_close(db);
    }
}

JNIEXPORT void JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_checkpoint(JNIEnv *env, jclass clazz, jlong dbHandle) {
    (void)clazz;
    relate_database db = (relate_database)(intptr_t)dbHandle;
    char *err = NULL;
    if (relate_checkpoint(db, &err) != RELATE_OK) {
        throw_and_free_error(env, "relate_checkpoint", err);
    } else if (err != NULL) {
        relate_free_string(err);
    }
}

JNIEXPORT jlong JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_connect(JNIEnv *env, jclass clazz, jlong dbHandle, jstring nsOrNull) {
    (void)clazz;
    relate_database db = (relate_database)(intptr_t)dbHandle;
    const char *c_ns = nsOrNull != NULL ? (*env)->GetStringUTFChars(env, nsOrNull, NULL) : NULL;
    relate_connection conn = NULL;
    char *err = NULL;
    relate_status st = relate_connect_namespace(db, c_ns, &conn, &err);
    if (c_ns != NULL) (*env)->ReleaseStringUTFChars(env, nsOrNull, c_ns);

    if (st != RELATE_OK || conn == NULL) {
        throw_and_free_error(env, "relate_connect_namespace", err);
        return 0;
    }
    if (err != NULL) relate_free_string(err);
    return (jlong)(intptr_t)conn;
}

JNIEXPORT void JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_disconnect(JNIEnv *env, jclass clazz, jlong connHandle) {
    (void)env;
    (void)clazz;
    relate_connection conn = (relate_connection)(intptr_t)connHandle;
    if (conn != NULL) {
        relate_disconnect(conn);
    }
}

JNIEXPORT void JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_setStatementTimeout(JNIEnv *env, jclass clazz, jlong connHandle, jlong timeoutMs) {
    (void)clazz;
    relate_connection conn = (relate_connection)(intptr_t)connHandle;
    char *err = NULL;
    if (relate_conn_set_statement_timeout(conn, (uint64_t)timeoutMs, &err) != RELATE_OK) {
        throw_and_free_error(env, "relate_conn_set_statement_timeout", err);
    } else if (err != NULL) {
        relate_free_string(err);
    }
}

JNIEXPORT void JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_begin(JNIEnv *env, jclass clazz, jlong connHandle) {
    (void)clazz;
    relate_connection conn = (relate_connection)(intptr_t)connHandle;
    char *err = NULL;
    if (relate_conn_begin(conn, &err) != RELATE_OK) {
        throw_and_free_error(env, "relate_conn_begin", err);
    } else if (err != NULL) {
        relate_free_string(err);
    }
}

JNIEXPORT jstring JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_commit(JNIEnv *env, jclass clazz, jlong connHandle) {
    (void)clazz;
    relate_connection conn = (relate_connection)(intptr_t)connHandle;
    char *bookmark = NULL;
    char *err = NULL;
    if (relate_conn_commit(conn, &bookmark, &err) != RELATE_OK) {
        if (bookmark != NULL) relate_free_string(bookmark);
        throw_and_free_error(env, "relate_conn_commit", err);
        return NULL;
    }
    if (err != NULL) relate_free_string(err);
    jstring res = bookmark != NULL ? cstr_to_jstring(env, bookmark) : NULL;
    if (bookmark != NULL) relate_free_string(bookmark);
    return res;
}

JNIEXPORT void JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_rollback(JNIEnv *env, jclass clazz, jlong connHandle) {
    (void)clazz;
    relate_connection conn = (relate_connection)(intptr_t)connHandle;
    char *err = NULL;
    if (relate_conn_rollback(conn, &err) != RELATE_OK) {
        throw_and_free_error(env, "relate_conn_rollback", err);
    } else if (err != NULL) {
        relate_free_string(err);
    }
}

JNIEXPORT jlong JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_paramsNew(JNIEnv *env, jclass clazz) {
    (void)env;
    (void)clazz;
    return (jlong)(intptr_t)relate_params_new();
}

JNIEXPORT void JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_paramsFree(JNIEnv *env, jclass clazz, jlong paramsHandle) {
    (void)env;
    (void)clazz;
    relate_params p = (relate_params)(intptr_t)paramsHandle;
    if (p != NULL) {
        relate_params_free(p);
    }
}

JNIEXPORT void JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_paramsPutNull(JNIEnv *env, jclass clazz, jlong paramsHandle, jstring name) {
    (void)clazz;
    const char *c_name = name != NULL ? (*env)->GetStringUTFChars(env, name, NULL) : NULL;
    char *err = NULL;
    relate_status st = relate_params_put_null((relate_params)(intptr_t)paramsHandle, c_name, &err);
    if (c_name != NULL) (*env)->ReleaseStringUTFChars(env, name, c_name);
    if (st != RELATE_OK) throw_and_free_error(env, "relate_params_put_null", err);
    else if (err != NULL) relate_free_string(err);
}

JNIEXPORT void JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_paramsPutBool(JNIEnv *env, jclass clazz, jlong paramsHandle, jstring name, jboolean val) {
    (void)clazz;
    const char *c_name = name != NULL ? (*env)->GetStringUTFChars(env, name, NULL) : NULL;
    char *err = NULL;
    relate_status st = relate_params_put_bool((relate_params)(intptr_t)paramsHandle, c_name, val ? 1 : 0, &err);
    if (c_name != NULL) (*env)->ReleaseStringUTFChars(env, name, c_name);
    if (st != RELATE_OK) throw_and_free_error(env, "relate_params_put_bool", err);
    else if (err != NULL) relate_free_string(err);
}

JNIEXPORT void JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_paramsPutInt(JNIEnv *env, jclass clazz, jlong paramsHandle, jstring name, jlong val) {
    (void)clazz;
    const char *c_name = name != NULL ? (*env)->GetStringUTFChars(env, name, NULL) : NULL;
    char *err = NULL;
    relate_status st = relate_params_put_int((relate_params)(intptr_t)paramsHandle, c_name, (int64_t)val, &err);
    if (c_name != NULL) (*env)->ReleaseStringUTFChars(env, name, c_name);
    if (st != RELATE_OK) throw_and_free_error(env, "relate_params_put_int", err);
    else if (err != NULL) relate_free_string(err);
}

JNIEXPORT void JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_paramsPutFloat(JNIEnv *env, jclass clazz, jlong paramsHandle, jstring name, jdouble val) {
    (void)clazz;
    const char *c_name = name != NULL ? (*env)->GetStringUTFChars(env, name, NULL) : NULL;
    char *err = NULL;
    relate_status st = relate_params_put_float((relate_params)(intptr_t)paramsHandle, c_name, (double)val, &err);
    if (c_name != NULL) (*env)->ReleaseStringUTFChars(env, name, c_name);
    if (st != RELATE_OK) throw_and_free_error(env, "relate_params_put_float", err);
    else if (err != NULL) relate_free_string(err);
}

JNIEXPORT void JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_paramsPutString(JNIEnv *env, jclass clazz, jlong paramsHandle, jstring name, jbyteArray utf8Bytes) {
    (void)clazz;
    const char *c_name = name != NULL ? (*env)->GetStringUTFChars(env, name, NULL) : NULL;
    jsize len = utf8Bytes != NULL ? (*env)->GetArrayLength(env, utf8Bytes) : 0;
    jbyte *bytes = (utf8Bytes != NULL && len > 0) ? (*env)->GetByteArrayElements(env, utf8Bytes, NULL) : NULL;

    char *err = NULL;
    relate_status st = relate_params_put_string(
        (relate_params)(intptr_t)paramsHandle,
        c_name,
        bytes != NULL ? (const char *)bytes : "",
        (size_t)len,
        &err);

    if (bytes != NULL) (*env)->ReleaseByteArrayElements(env, utf8Bytes, bytes, JNI_ABORT);
    if (c_name != NULL) (*env)->ReleaseStringUTFChars(env, name, c_name);
    if (st != RELATE_OK) throw_and_free_error(env, "relate_params_put_string", err);
    else if (err != NULL) relate_free_string(err);
}

JNIEXPORT jlong JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_paramsPutList(JNIEnv *env, jclass clazz, jlong paramsHandle, jstring name) {
    (void)clazz;
    const char *c_name = name != NULL ? (*env)->GetStringUTFChars(env, name, NULL) : NULL;
    relate_params child = NULL;
    char *err = NULL;
    relate_status st = relate_params_put_list((relate_params)(intptr_t)paramsHandle, c_name, &child, &err);
    if (c_name != NULL) (*env)->ReleaseStringUTFChars(env, name, c_name);
    if (st != RELATE_OK || child == NULL) {
        throw_and_free_error(env, "relate_params_put_list", err);
        return 0;
    }
    if (err != NULL) relate_free_string(err);
    return (jlong)(intptr_t)child;
}

JNIEXPORT jlong JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_paramsPutMap(JNIEnv *env, jclass clazz, jlong paramsHandle, jstring name) {
    (void)clazz;
    const char *c_name = name != NULL ? (*env)->GetStringUTFChars(env, name, NULL) : NULL;
    relate_params child = NULL;
    char *err = NULL;
    relate_status st = relate_params_put_map((relate_params)(intptr_t)paramsHandle, c_name, &child, &err);
    if (c_name != NULL) (*env)->ReleaseStringUTFChars(env, name, c_name);
    if (st != RELATE_OK || child == NULL) {
        throw_and_free_error(env, "relate_params_put_map", err);
        return 0;
    }
    if (err != NULL) relate_free_string(err);
    return (jlong)(intptr_t)child;
}

JNIEXPORT jobject JNICALL
Java_red_mabu_klarbefund_relate_NativeRelate_queryParams(JNIEnv *env, jclass clazz, jlong connHandle, jstring cypher, jlong paramsHandle) {
    (void)clazz;
    if (cypher == NULL) {
        throw_relate_json(env, "cypher is null", NULL);
        return NULL;
    }
    const char *c_cypher = (*env)->GetStringUTFChars(env, cypher, NULL);
    if (c_cypher == NULL) return NULL;

    relate_query_result res = NULL;
    char *err = NULL;
    relate_status st = relate_query_params(
        (relate_connection)(intptr_t)connHandle,
        c_cypher,
        (relate_params)(intptr_t)paramsHandle,
        &res,
        &err);
    (*env)->ReleaseStringUTFChars(env, cypher, c_cypher);

    if (st != RELATE_OK) {
        if (res != NULL) relate_destroy_result(res);
        throw_and_free_error(env, "relate_query_params", err);
        return NULL;
    }
    if (err != NULL) relate_free_string(err);

    if (res != NULL && relate_result_is_error(res) != 0) {
        const char *rerr = relate_result_error_json(res);
        throw_relate_json(env, "Cypher statement error", rerr);
        relate_destroy_result(res);
        return NULL;
    }

    long long cols = res != NULL ? relate_column_count(res) : 0;
    long long rows = res != NULL ? relate_row_count(res) : 0;

    jstring *col_names = NULL;
    if (cols > 0) {
        col_names = (jstring *)calloc((size_t)cols, sizeof(jstring));
        for (long long c = 0; c < cols; c++) {
            col_names[c] = cstr_to_jstring(env, relate_column_name(res, c));
        }
    }

    jobject result_rows = (*env)->NewObject(env, cls_ArrayList, mid_ArrayList_init, rows > 0 ? (jint)rows : 0);
    if (result_rows == NULL) {
        if (col_names != NULL) {
            for (long long c = 0; c < cols; c++) {
                if (col_names[c] != NULL) (*env)->DeleteLocalRef(env, col_names[c]);
            }
            free(col_names);
        }
        if (res != NULL) relate_destroy_result(res);
        return NULL;
    }

    for (long long r = 0; r < rows; r++) {
        jobject row_map = (*env)->NewObject(env, cls_LinkedHashMap, mid_LinkedHashMap_init);
        if (row_map == NULL) break;
        for (long long c = 0; c < cols; c++) {
            relate_value cell = relate_value_at(res, r, c);
            jobject jval = convert_value(env, cell, 0);
            if ((*env)->ExceptionCheck(env)) {
                if (jval != NULL) (*env)->DeleteLocalRef(env, jval);
                (*env)->DeleteLocalRef(env, row_map);
                goto cleanup;
            }
            jobject prev = (*env)->CallObjectMethod(env, row_map, mid_LinkedHashMap_put, col_names[c], jval);
            if (prev != NULL) (*env)->DeleteLocalRef(env, prev);
            if (jval != NULL) (*env)->DeleteLocalRef(env, jval);
        }
        (*env)->CallBooleanMethod(env, result_rows, mid_ArrayList_add, row_map);
        (*env)->DeleteLocalRef(env, row_map);
    }

cleanup:
    if (col_names != NULL) {
        for (long long c = 0; c < cols; c++) {
            if (col_names[c] != NULL) (*env)->DeleteLocalRef(env, col_names[c]);
        }
        free(col_names);
    }
    if (res != NULL) {
        relate_destroy_result(res);
    }
    return (*env)->ExceptionCheck(env) ? NULL : result_rows;
}
