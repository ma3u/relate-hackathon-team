package red.mabu.klarbefund.ingest

import java.util.Locale

/**
 * A recognised analyte. [loincCode] and [loincDisplay] are null when the unit does not fit any
 * code the dictionary knows for it: the value then needs review instead of a guessed code.
 */
data class AnalyteMatch(
    val analyteKey: String,
    val loincCode: String?,
    val loincDisplay: String?,
    val canonicalUnit: String,
)

private data class AnalyteSpec(
    val analyteKey: String,
    val defaultLoinc: String,
    val loincDisplay: String,
    val defaultUnit: String,
    val unitLoincs: Map<String, String> = emptyMap(),
    val aliases: List<String>,
)

/**
 * Offline clinical analyte and UCUM dictionary aligned with Klarbefund's
 * `reference_ranges.json` and `knowledge.py`. Never invents LOINC codes for
 * unrecognised lines.
 */
object AnalyteDictionary {
    private val specs: List<AnalyteSpec> = listOf(
        AnalyteSpec(
            analyteKey = "cholesterol-ldl",
            defaultLoinc = "2089-1",
            loincDisplay = "Cholesterol in LDL [Mass/volume] in Serum or Plasma",
            defaultUnit = "mg/dL",
            unitLoincs = mapOf("mg/dL" to "2089-1", "mmol/L" to "22748-8"),
            aliases = listOf("ldl-cholesterin", "ldl cholesterin", "ldl cholesterol", "ldl-c", "ldl-chol", "ldl"),
        ),
        AnalyteSpec(
            analyteKey = "cholesterol-hdl",
            defaultLoinc = "2085-9",
            loincDisplay = "Cholesterol in HDL [Mass/volume] in Serum or Plasma",
            defaultUnit = "mg/dL",
            unitLoincs = mapOf("mg/dL" to "2085-9", "mmol/L" to "14646-4"),
            aliases = listOf("hdl-cholesterin", "hdl cholesterin", "hdl cholesterol", "hdl-c", "hdl-chol", "hdl"),
        ),
        AnalyteSpec(
            analyteKey = "cholesterol-non-hdl",
            defaultLoinc = "43396-1",
            loincDisplay = "Cholesterol non HDL [Mass/volume] in Serum or Plasma",
            defaultUnit = "mg/dL",
            unitLoincs = mapOf("mg/dL" to "43396-1", "mmol/L" to "70204-3"),
            aliases = listOf("non-hdl-cholesterin", "non-hdl cholesterin", "non-hdl cholesterol", "non-hdl", "nicht-hdl-cholesterin"),
        ),
        AnalyteSpec(
            analyteKey = "cholesterol-total",
            defaultLoinc = "2093-3",
            loincDisplay = "Cholesterol [Mass/volume] in Serum or Plasma",
            defaultUnit = "mg/dL",
            unitLoincs = mapOf("mg/dL" to "2093-3", "mmol/L" to "14647-2"),
            aliases = listOf("gesamtcholesterin", "gesamt-cholesterin", "cholesterin gesamt", "total cholesterol", "cholesterin", "cholesterol"),
        ),
        AnalyteSpec(
            analyteKey = "apolipoprotein-b",
            defaultLoinc = "1884-6",
            loincDisplay = "Apolipoprotein B [Mass/volume] in Serum or Plasma",
            defaultUnit = "mg/dL",
            aliases = listOf("apolipoprotein b", "apolipoprotein-b", "apo b", "apob", "apo-b"),
        ),
        AnalyteSpec(
            analyteKey = "apolipoprotein-a1",
            defaultLoinc = "1869-7",
            loincDisplay = "Apolipoprotein A-I [Mass/volume] in Serum or Plasma",
            defaultUnit = "mg/dL",
            aliases = listOf("apolipoprotein a1", "apolipoprotein a-1", "apo a1", "apoa1", "apo-a1"),
        ),
        AnalyteSpec(
            analyteKey = "lipoprotein-a",
            defaultLoinc = "10835-7",
            loincDisplay = "Lipoprotein a [Mass/volume] in Serum or Plasma",
            defaultUnit = "mg/dL",
            unitLoincs = mapOf("mg/dL" to "10835-7", "g/L" to "10835-7", "nmol/L" to "43583-4"),
            aliases = listOf("lipoprotein(a)", "lipoprotein (a)", "lipoprotein a", "lp(a)", "lpa"),
        ),
        AnalyteSpec(
            analyteKey = "triglycerides",
            defaultLoinc = "2571-8",
            loincDisplay = "Triglyceride [Mass/volume] in Serum or Plasma",
            defaultUnit = "mg/dL",
            unitLoincs = mapOf("mg/dL" to "2571-8", "mmol/L" to "14927-8"),
            aliases = listOf("triglyceride", "triglyzeride", "triglycerides", "tg"),
        ),
        AnalyteSpec(
            analyteKey = "hba1c",
            defaultLoinc = "4548-4",
            loincDisplay = "Hemoglobin A1c/Hemoglobin.total in Blood",
            defaultUnit = "%",
            unitLoincs = mapOf("%" to "4548-4", "mmol/mol" to "59261-8"),
            aliases = listOf("hba1c", "hb a1c", "glykohamoglobin", "glykohaemoglobin", "glycohemoglobin"),
        ),
        AnalyteSpec(
            analyteKey = "glucose",
            defaultLoinc = "2345-7",
            loincDisplay = "Glucose [Mass/volume] in Serum or Plasma",
            defaultUnit = "mg/dL",
            unitLoincs = mapOf("mg/dL" to "2345-7", "mmol/L" to "14749-6"),
            aliases = listOf("nuchternglucose", "nuechternglucose", "fasting glucose", "blutzucker", "glucose", "glukose"),
        ),
        AnalyteSpec(
            analyteKey = "nt-probnp",
            defaultLoinc = "33762-6",
            loincDisplay = "Natriuretic peptide.B prohormone N-Terminal [Mass/volume] in Serum or Plasma",
            defaultUnit = "pg/mL",
            aliases = listOf("nt-probnp", "nt probnp", "ntprobnp", "pro-bnp", "probnp"),
        ),
        AnalyteSpec(
            analyteKey = "ferritin",
            defaultLoinc = "2276-4",
            loincDisplay = "Ferritin [Mass/volume] in Serum or Plasma",
            defaultUnit = "ug/L",
            aliases = listOf("ferritin", "serum-ferritin"),
        ),
        AnalyteSpec(
            analyteKey = "crp-hs",
            defaultLoinc = "30522-7",
            loincDisplay = "C reactive protein [Mass/volume] in Serum or Plasma by High sensitivity method",
            defaultUnit = "mg/L",
            aliases = listOf("hs-crp", "hscrp", "hs crp", "high-sensitivity crp", "crp ultrasensitiv"),
        ),
        AnalyteSpec(
            analyteKey = "crp",
            defaultLoinc = "1988-5",
            loincDisplay = "C reactive protein [Mass/volume] in Serum or Plasma",
            defaultUnit = "mg/dL",
            aliases = listOf("crp", "c-reaktives protein", "c reaktives protein", "c-reactive protein", "crp (quantitativ)"),
        ),
        AnalyteSpec(
            analyteKey = "ast",
            defaultLoinc = "1920-8",
            loincDisplay = "Aspartate aminotransferase [Enzymatic activity/volume] in Serum or Plasma",
            defaultUnit = "U/L",
            aliases = listOf("ast", "asat", "got", "got (asat)", "got/ast", "ast (got)"),
        ),
        AnalyteSpec(
            analyteKey = "alt",
            defaultLoinc = "1742-6",
            loincDisplay = "Alanine aminotransferase [Enzymatic activity/volume] in Serum or Plasma",
            defaultUnit = "U/L",
            aliases = listOf("alt", "alat", "gpt", "gpt (alat)", "gpt/alt", "alt (gpt)"),
        ),
        AnalyteSpec(
            analyteKey = "ggt",
            defaultLoinc = "2324-2",
            loincDisplay = "Gamma glutamyl transferase [Enzymatic activity/volume] in Serum or Plasma",
            defaultUnit = "U/L",
            aliases = listOf("ggt", "gamma-gt", "gammagt", "gamma gt", "y-gt"),
        ),
        AnalyteSpec(
            analyteKey = "alkaline-phosphatase",
            defaultLoinc = "6768-6",
            loincDisplay = "Alkaline phosphatase [Enzymatic activity/volume] in Serum or Plasma",
            defaultUnit = "U/L",
            aliases = listOf("alkalische phosphatase", "alkaline phosphatase", "ap", "alp"),
        ),
        AnalyteSpec(
            analyteKey = "ldh",
            defaultLoinc = "2532-0",
            loincDisplay = "Lactate dehydrogenase [Enzymatic activity/volume] in Serum or Plasma",
            defaultUnit = "U/L",
            aliases = listOf("ldh", "laktatdehydrogenase", "lactate dehydrogenase"),
        ),
        AnalyteSpec(
            analyteKey = "bilirubin-total",
            defaultLoinc = "1975-2",
            loincDisplay = "Bilirubin.total [Mass/volume] in Serum or Plasma",
            defaultUnit = "mg/dL",
            unitLoincs = mapOf("mg/dL" to "1975-2", "umol/L" to "14631-6"),
            aliases = listOf("bilirubin gesamt", "gesamt-bilirubin", "bilirubin total", "total bilirubin", "bilirubin"),
        ),
        AnalyteSpec(
            analyteKey = "creatinine",
            defaultLoinc = "2160-0",
            loincDisplay = "Creatinine [Mass/volume] in Serum or Plasma",
            defaultUnit = "mg/dL",
            unitLoincs = mapOf("mg/dL" to "2160-0", "umol/L" to "14682-9"),
            aliases = listOf("kreatinin", "creatinine", "creatinin", "kreatinin im serum"),
        ),
        AnalyteSpec(
            analyteKey = "egfr",
            defaultLoinc = "62238-1",
            loincDisplay = "Glomerular filtration rate/1.73 sq M.predicted [Volume Rate/Area] in Serum, Plasma or Blood by Creatinine-based formula (CKD-EPI)",
            defaultUnit = "mL/min/{1.73_m2}",
            aliases = listOf("egfr", "gfr", "egfr (ckd-epi)", "ckd-epi", "gfr (ckd-epi)"),
        ),
        AnalyteSpec(
            analyteKey = "urea",
            defaultLoinc = "3091-6",
            loincDisplay = "Urea [Mass/volume] in Serum or Plasma",
            defaultUnit = "mg/dL",
            unitLoincs = mapOf("mg/dL" to "3091-6", "mmol/L" to "22664-7"),
            aliases = listOf("harnstoff", "urea", "bun"),
        ),
        AnalyteSpec(
            analyteKey = "urate",
            defaultLoinc = "3084-1",
            loincDisplay = "Urate [Mass/volume] in Serum or Plasma",
            defaultUnit = "mg/dL",
            unitLoincs = mapOf("mg/dL" to "3084-1", "umol/L" to "14933-6"),
            aliases = listOf("harnsaure", "harnsaeure", "uric acid", "urat", "urate"),
        ),
        AnalyteSpec(
            analyteKey = "tsh",
            defaultLoinc = "3016-3",
            loincDisplay = "Thyrotropin [Units/volume] in Serum or Plasma",
            defaultUnit = "m[IU]/L",
            aliases = listOf("tsh", "tsh basal", "thyrotropin", "tsh (basal)"),
        ),
        AnalyteSpec(
            analyteKey = "vitamin-d",
            defaultLoinc = "62292-8",
            loincDisplay = "25-hydroxyvitamin D3 [Mass/volume] in Serum or Plasma",
            defaultUnit = "ng/mL",
            unitLoincs = mapOf("ng/mL" to "62292-8", "ug/L" to "62292-8", "nmol/L" to "68438-1"),
            aliases = listOf("vitamin d", "vitamin-d", "25-oh-vitamin d", "25-hydroxyvitamin d", "25(oh)d", "25-oh-d3", "vit d"),
        ),
        AnalyteSpec(
            analyteKey = "vitamin-b12",
            defaultLoinc = "2132-9",
            loincDisplay = "Cobalamin (Vitamin B12) [Mass/volume] in Serum or Plasma",
            defaultUnit = "pg/mL",
            unitLoincs = mapOf("pg/mL" to "2132-9", "ng/L" to "2132-9", "pmol/L" to "14685-2"),
            aliases = listOf("vitamin b12", "vitamin-b12", "vit b12", "b12", "cobalamin"),
        ),
        AnalyteSpec(
            analyteKey = "folate",
            defaultLoinc = "2284-8",
            loincDisplay = "Folate [Mass/volume] in Serum or Plasma",
            defaultUnit = "ng/mL",
            aliases = listOf("folsaure", "folsaeure", "folate", "folic acid"),
        ),
        AnalyteSpec(
            analyteKey = "haemoglobin",
            defaultLoinc = "718-7",
            loincDisplay = "Hemoglobin [Mass/volume] in Blood",
            defaultUnit = "g/dL",
            unitLoincs = mapOf("g/dL" to "718-7", "g/L" to "718-7", "mmol/L" to "59260-0"),
            aliases = listOf("hamoglobin", "haemoglobin", "hemoglobin", "hb"),
        ),
        AnalyteSpec(
            analyteKey = "haematocrit",
            defaultLoinc = "4544-3",
            loincDisplay = "Hematocrit [Volume Fraction] of Blood",
            defaultUnit = "%",
            aliases = listOf("hamatokrit", "haematokrit", "hematocrit", "hkt", "hct"),
        ),
        AnalyteSpec(
            analyteKey = "leukocytes",
            defaultLoinc = "6690-2",
            loincDisplay = "Leukocytes [#/volume] in Blood",
            defaultUnit = "10*3/uL",
            aliases = listOf("leukozyten", "leukocytes", "wbc", "leukos"),
        ),
        AnalyteSpec(
            analyteKey = "erythrocytes",
            defaultLoinc = "789-8",
            loincDisplay = "Erythrocytes [#/volume] in Blood",
            defaultUnit = "10*6/uL",
            aliases = listOf("erythrozyten", "erythrocytes", "rbc", "erys"),
        ),
        AnalyteSpec(
            analyteKey = "platelets",
            defaultLoinc = "777-3",
            loincDisplay = "Platelets [#/volume] in Blood",
            defaultUnit = "10*3/uL",
            aliases = listOf("thrombozyten", "platelets", "thrombos", "plt"),
        ),
        AnalyteSpec(
            analyteKey = "mcv",
            defaultLoinc = "787-2",
            loincDisplay = "MCV [Entitic volume] in Red Blood Cells",
            defaultUnit = "fL",
            aliases = listOf("mcv"),
        ),
        AnalyteSpec(
            analyteKey = "mch",
            defaultLoinc = "785-6",
            loincDisplay = "MCH [Entitic mass] in Red Blood Cells",
            defaultUnit = "pg",
            aliases = listOf("mch"),
        ),
        AnalyteSpec(
            analyteKey = "mchc",
            defaultLoinc = "786-4",
            loincDisplay = "MCHC [Mass/volume] in Red Blood Cells",
            defaultUnit = "g/dL",
            aliases = listOf("mchc"),
        ),
        AnalyteSpec(
            analyteKey = "albumin",
            defaultLoinc = "1751-7",
            loincDisplay = "Albumin [Mass/volume] in Serum or Plasma",
            defaultUnit = "g/dL",
            aliases = listOf("albumin", "serumalbumin"),
        ),
        AnalyteSpec(
            analyteKey = "protein-total",
            defaultLoinc = "2885-2",
            loincDisplay = "Protein [Mass/volume] in Serum or Plasma",
            defaultUnit = "g/dL",
            aliases = listOf("eiweiss gesamt", "eiweiss", "gesamteiweiss", "total protein", "protein total"),
        ),
        AnalyteSpec(
            analyteKey = "potassium",
            defaultLoinc = "2823-3",
            loincDisplay = "Potassium [Moles/volume] in Serum or Plasma",
            defaultUnit = "mmol/L",
            aliases = listOf("kalium", "potassium", "k+"),
        ),
        AnalyteSpec(
            analyteKey = "sodium",
            defaultLoinc = "2951-2",
            loincDisplay = "Sodium [Moles/volume] in Serum or Plasma",
            defaultUnit = "mmol/L",
            aliases = listOf("natrium", "sodium", "na+"),
        ),
        AnalyteSpec(
            analyteKey = "calcium",
            defaultLoinc = "17861-6",
            loincDisplay = "Calcium [Mass/volume] in Serum or Plasma",
            defaultUnit = "mmol/L",
            unitLoincs = mapOf("mg/dL" to "17861-6", "mmol/L" to "2000-8"),
            aliases = listOf("calcium", "kalzium", "ca"),
        ),
        AnalyteSpec(
            analyteKey = "magnesium",
            defaultLoinc = "2601-3",
            loincDisplay = "Magnesium [Moles/volume] in Serum or Plasma",
            defaultUnit = "mmol/L",
            unitLoincs = mapOf("mg/dL" to "19123-9", "mmol/L" to "2601-3"),
            aliases = listOf("magnesium", "mg"),
        ),
        AnalyteSpec(
            analyteKey = "iron",
            defaultLoinc = "2498-4",
            loincDisplay = "Iron [Mass/volume] in Serum or Plasma",
            defaultUnit = "ug/dL",
            unitLoincs = mapOf("ug/dL" to "2498-4", "umol/L" to "14798-3"),
            aliases = listOf("eisen", "iron", "fe"),
        ),
        AnalyteSpec(
            analyteKey = "transferrin-saturation",
            defaultLoinc = "2502-3",
            loincDisplay = "Iron saturation [Mass Fraction] in Serum or Plasma",
            defaultUnit = "%",
            aliases = listOf("transferrinsattigung", "transferrin-sattigung", "transferrinsaettigung", "transferrin saturation", "tsat"),
        ),
        AnalyteSpec(
            analyteKey = "homocysteine",
            defaultLoinc = "13965-9",
            loincDisplay = "Homocysteine [Moles/volume] in Serum or Plasma",
            defaultUnit = "umol/L",
            aliases = listOf("homocystein", "homocysteine"),
        ),
        AnalyteSpec(
            analyteKey = "body-weight",
            defaultLoinc = "29463-7",
            loincDisplay = "Body weight",
            defaultUnit = "kg",
            aliases = listOf("korpergewicht", "koerpergewicht", "gewicht", "body weight", "weight"),
        ),
        AnalyteSpec(
            analyteKey = "bmi",
            defaultLoinc = "39156-5",
            loincDisplay = "Body mass index (BMI) [Ratio]",
            defaultUnit = "kg/m2",
            aliases = listOf("bmi", "body mass index", "body-mass-index"),
        ),
        AnalyteSpec(
            analyteKey = "waist-circumference",
            defaultLoinc = "8280-0",
            loincDisplay = "Waist Circumference at umbilicus by Tape measure",
            defaultUnit = "cm",
            aliases = listOf("taillenumfang", "bauchumfang", "waist circumference", "waist"),
        ),
    )

    /** Displays for the unit-specific codes in `unitLoincs` that are not a spec's `defaultLoinc`. */
    private val alternateLoincDisplays: Map<String, String> = mapOf(
        "22748-8" to "Cholesterol in LDL [Moles/volume] in Serum or Plasma",
        "14646-4" to "Cholesterol in HDL [Moles/volume] in Serum or Plasma",
        "70204-3" to "Cholesterol non HDL [Moles/volume] in Serum or Plasma",
        "14647-2" to "Cholesterol [Moles/volume] in Serum or Plasma",
        "43583-4" to "Lipoprotein a [Moles/volume] in Serum or Plasma",
        "14927-8" to "Triglyceride [Moles/volume] in Serum or Plasma",
        "59261-8" to "Hemoglobin A1c/Hemoglobin.total standardized per IFCC-RMP for CDT in Blood",
        "14749-6" to "Glucose [Moles/volume] in Serum or Plasma",
        "14631-6" to "Bilirubin.total [Moles/volume] in Serum or Plasma",
        "14682-9" to "Creatinine [Moles/volume] in Serum or Plasma",
        "22664-7" to "Urea [Moles/volume] in Serum or Plasma",
        "14933-6" to "Urate [Moles/volume] in Serum or Plasma",
        "68438-1" to "25-Hydroxyvitamin D3+25-Hydroxyvitamin D2 [Moles/volume] in Serum or Plasma",
        "14685-2" to "Cobalamin (Vitamin B12) [Moles/volume] in Serum or Plasma",
        "59260-0" to "Hemoglobin [Moles/volume] in Blood",
        "2000-8" to "Calcium [Moles/volume] in Serum or Plasma",
        "19123-9" to "Magnesium [Mass/volume] in Serum or Plasma",
        "14798-3" to "Iron [Moles/volume] in Serum or Plasma",
    )

    // A [Mass/volume] or [Moles/volume] code holds for any unit of that same kind (mg/dL and g/L
    // are both mass concentrations), so these units keep the default code. Anything else is unset.
    private val massPerVolumeUnits = setOf(
        "mg/dL", "g/dL", "g/L", "mg/L", "ug/dL", "ug/L", "ng/mL", "ng/L", "pg/mL",
    )
    private val molesPerVolumeUnits = setOf("mmol/L", "umol/L", "nmol/L", "pmol/L")

    private val aliasIndex: Map<String, AnalyteSpec> by lazy {
        val map = LinkedHashMap<String, AnalyteSpec>()
        for (spec in specs) {
            for (alias in spec.aliases) {
                map.putIfAbsent(normalizeName(alias), spec)
            }
        }
        map
    }

    private val ucumAliases: Map<String, String> = mapOf(
        "mg/dl" to "mg/dL",
        "mg%" to "mg/dL",
        "mmol/l" to "mmol/L",
        "mmol/mol" to "mmol/mol",
        "umol/l" to "umol/L",
        "µmol/l" to "umol/L",
        "pmol/l" to "pmol/L",
        "nmol/l" to "nmol/L",
        "pg/ml" to "pg/mL",
        "ng/ml" to "ng/mL",
        "ng/l" to "ng/L",
        "ug/l" to "ug/L",
        "µg/l" to "ug/L",
        "ug/dl" to "ug/dL",
        "µg/dl" to "ug/dL",
        "g/dl" to "g/dL",
        "g/l" to "g/L",
        "mg/l" to "mg/L",
        "u/l" to "U/L",
        "iu/l" to "U/L",
        "u/ml" to "U/mL",
        "m[iu]/l" to "m[IU]/L",
        "mu/l" to "m[IU]/L",
        "miu/l" to "m[IU]/L",
        "u[iu]/ml" to "u[IU]/mL",
        "uiu/ml" to "u[IU]/mL",
        "µu/ml" to "u[IU]/mL",
        "10*3/ul" to "10*3/uL",
        "10^3/ul" to "10*3/uL",
        "tsd/ul" to "10*3/uL",
        "tsd/µl" to "10*3/uL",
        "/nl" to "10*3/uL",
        "10*6/ul" to "10*6/uL",
        "10^6/ul" to "10*6/uL",
        "mio/ul" to "10*6/uL",
        "mio/µl" to "10*6/uL",
        "/pl" to "10*6/uL",
        "10*9/l" to "10*9/L",
        "10^9/l" to "10*9/L",
        "10*12/l" to "10*12/L",
        "10^12/l" to "10*12/L",
        "/ul" to "/uL",
        "/µl" to "/uL",
        "fl" to "fL",
        "pg" to "pg",
        "%" to "%",
        "kg" to "kg",
        "cm" to "cm",
        "kg/m2" to "kg/m2",
        "kg/m²" to "kg/m2",
        "ml/min/1.73m2" to "mL/min/{1.73_m2}",
        "ml/min/1,73m2" to "mL/min/{1.73_m2}",
        "ml/min/1.73m²" to "mL/min/{1.73_m2}",
        "ml/min/{1.73_m2}" to "mL/min/{1.73_m2}",
        "ml/min" to "mL/min/{1.73_m2}",
        "ukat/l" to "ukat/L",
        "µkat/l" to "ukat/L",
    )

    fun canonicalizeUnit(rawUnit: String?): String {
        val cleaned = rawUnit.orEmpty()
            .trim()
            .replace("µ", "u")
            .replace("μ", "u")
            .replace("²", "2")
            .replace(" ", "")
        if (cleaned.isEmpty()) return ""
        return ucumAliases[cleaned.lowercase(Locale.ROOT)] ?: cleaned
    }

    fun match(rawName: String, rawUnit: String?): AnalyteMatch? {
        val key = normalizeName(rawName)
        if (key.isEmpty()) return null
        val spec = aliasIndex[key] ?: fuzzyMatch(key) ?: return null
        val canonicalUnit = canonicalizeUnit(rawUnit).ifEmpty { spec.defaultUnit }
        val loincCode = spec.unitLoincs[canonicalUnit]
            ?: spec.defaultLoinc.takeIf { defaultLoincFitsUnit(spec, canonicalUnit) }
        return AnalyteMatch(
            analyteKey = spec.analyteKey,
            loincCode = loincCode,
            loincDisplay = loincCode?.let { displayFor(spec, it) },
            canonicalUnit = canonicalUnit,
        )
    }

    private fun defaultLoincFitsUnit(spec: AnalyteSpec, canonicalUnit: String): Boolean = when {
        canonicalUnit == spec.defaultUnit -> true
        "[Mass/volume]" in spec.loincDisplay -> canonicalUnit in massPerVolumeUnits
        "[Moles/volume]" in spec.loincDisplay -> canonicalUnit in molesPerVolumeUnits
        else -> false
    }

    private fun displayFor(spec: AnalyteSpec, loincCode: String): String? =
        if (loincCode == spec.defaultLoinc) spec.loincDisplay else alternateLoincDisplays[loincCode]

    /** Unit-specific codes without a display; empty when every code shows its own text. */
    internal fun unitLoincsWithoutDisplay(): List<String> =
        specs.flatMap { spec -> spec.unitLoincs.values.filter { displayFor(spec, it) == null } }

    private fun fuzzyMatch(normalizedKey: String): AnalyteSpec? {
        if (normalizedKey.length < 4) return null
        val hit = aliasIndex.entries
            .sortedByDescending { it.key.length }
            .firstOrNull { (alias, _) ->
                alias.length >= 5 && (normalizedKey == alias || normalizedKey.startsWith("$alias "))
            }
            ?: return null
        // Every dictionary code is a blood/serum/plasma code: "Kreatinin (Urin)" or
        // "Glucose im Urin" must stay unmapped rather than borrow the serum LOINC.
        val remainder = normalizedKey.removePrefix(hit.key)
        if (namesOtherSpecimen(remainder)) return null
        return hit.value
    }

    private val otherSpecimenWords = setOf(
        "urin", "urine", "harn", "sammelurin", "spontanurin", "morgenurin", "mittelstrahlurin",
        "liquor", "csf", "stuhl", "stool", "faeces", "fazes", "feces",
        "speichel", "saliva", "punktat", "pleura", "aszites", "ascites", "sperma", "ejakulat",
    )

    internal fun namesOtherSpecimen(remainder: String): Boolean =
        remainder.split(Regex("[^a-z]+")).any { it in otherSpecimenWords }

    internal fun normalizeName(raw: String): String {
        val ascii = raw.lowercase(Locale.ROOT)
            .replace("ä", "a")
            .replace("ö", "o")
            .replace("ü", "u")
            .replace("ß", "ss")
            .replace('\u00A0', ' ')
        return ascii
            .replace(Regex("[^a-z0-9()/+\\- ]+"), " ")
            .replace(Regex("\\s+"), " ")
            .trim()
    }
}
