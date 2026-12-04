/* FocusPlus landing page — bilingual AR (RTL) / FR (LTR), no dependencies, no tracking. */
(function () {
  "use strict";

  var APP_VERSION = "1.1.1";
  var STORAGE_KEY = "focusplus.site.language";

  var I18N = {
    ar: {
      pageTitle: "FocusPlus — نظام الحضور البيومتري | OPGI M'Sila",
      metaDescription: "نظام الحضور والانصراف البيومتري لديوان الترقية والتسيير العقاري بالمسيلة: يعمل دون إنترنت، قاعدة SQLite لكل حاسوب، عربي RTL وفرنسي LTR.",
      skip: "تخطَّ إلى المحتوى",
      brandSub: "نظام الحضور البيومتري — ديوان الترقية والتسيير العقاري بالمسيلة",
      navLabel: "التنقل الرئيسي",
      navFeatures: "المزايا",
      navInstall: "التثبيت",
      navFirstRun: "أول تشغيل",
      navDevices: "الأجهزة",
      navRequirements: "المتطلبات",
      navLimitations: "القيود",
      langGroup: "اختيار اللغة",
      heroKicker: "ديوان الترقية والتسيير العقاري — ولاية المسيلة",
      versionLabel: "الإصدار",
      heroLead: "الحضور والانصراف البيومتري لديوان الترقية والتسيير العقاري بالمسيلة: يعمل دون إنترنت، قاعدة SQLite محلية لكل حاسوب، وواجهة كاملة بالعربية (من اليمين إلى اليسار) والفرنسية (من اليسار إلى اليمين).",
      dlWindows: "تحميل لنظام Windows",
      dlWindowsSub: "مثبّت 64-بت",
      dlWindowsZip: "أرشيف ZIP",
      dlLinux: "تحميل لنظام Linux",
      dlLinuxSub: "حزمة .deb أو أرشيف",
      dlLinuxTar: "أرشيف .tar.gz",
      sizeNote: "حزم مستقلة بحجم يقارب 100 ميغابايت — لا حاجة لتثبيت .NET.",
      checksumLabel: "مجموع التحقق SHA-256:",
      panelTitle: "جهاز تم التحقق منه",
      panelSite: "موقع OPGI المسيلة",
      panelModel: "الطراز",
      panelSerial: "الرقم التسلسلي",
      panelFirmware: "البرنامج الثابت",
      panelUsers: "المستخدمون",
      panelPunches: "التسجيلات",
      panelFoot: "بروتوكول TCP 4370 أصلي · دون أي DLL خارجي",
      featuresKicker: "ما الذي يقدّمه",
      featuresTitle: "نظام حضور كامل، محلي بالكامل",
      featuresIntro: "خمس مساحات عمل: لوحة القيادة، الأجهزة، الموظفون، الحضور، الإعدادات. لا حسابات سحابية ولا خادم مركزي في هذا الإصدار.",
      feat1Title: "الموظفون والهيكل التنظيمي",
      feat1Body: "ملفات الموظفين، الأرقام الوظيفية، المصالح والورديات. الأرشفة بدل الحذف النهائي، وقاعدة جديدة تبدأ فارغة: 0 موظف، 0 جهاز، 0 تسجيل، مع تهيئة أساس OPGI فقط.",
      feat2Title: "أجهزة ZKTeco أصلية",
      feat2Body: "بروتوكول TCP 4370 خالص، اكتشاف الشبكة، حالات واضحة (مُتحقق، كلمة مرور مطلوبة، غير متحقق، غير متصل)، مزامنة الساعة وسحب التسجيلات دون تكرار.",
      feat3Title: "الحضور والاستثناءات",
      feat3Body: "كشوف 7 أيام وشهرية، تأخيرات وغيابات وساعات إضافية، الجمعة راحة افتراضية، وتصحيحات يدوية مسجلة في سجل التدقيق.",
      feat4Title: "نسخ احتياطية يومية",
      feat4Body: "نسخة يومية واحدة تم التحقق منها عبر VACUUM INTO، مع الاحتفاظ بأحدث 30 نسخة يومية و12 أرشيفاً شهرياً، واستعادة تسبقها نسخة أمان.",
      feat5Title: "محلي أولاً، عربي وفرنسي",
      feat5Body: "قاعدة SQLite لكل حاسوب، دون سحابة أو خادم. تبديل كامل بين العربية RTL والفرنسية LTR، مع إبقاء العناوين والأرقام والقيم التقنية باتجاه LTR.",
      installKicker: "التثبيت",
      installTitle: "ثبّت FocusPlus على حاسوبك",
      installIntro: "اختر الحزمة المناسبة. كل الحزم مستقلة وتحتوي على بيئة .NET المطلوبة.",
      winTitle: "Windows 10 / 11 (64-بت)",
      winStep1: "نزّل FocusPlus-windows-x64-setup.exe من الأزرار أعلاه.",
      winStep2: "شغّل المثبّت واتبع الخطوات.",
      winStep3: "تحقق من البصمة (اختياري) وقارنها بملف SHA256SUMS.txt:",
      winStep4: "شغّل FocusPlus من قائمة ابدأ.",
      winSmartTitle: "ملاحظة SmartScreen",
      winSmartBody: "البنية الحالية غير موقّعة رقمياً. قد يعرض Windows «تمت حماية جهازك»: اختر «مزيد من المعلومات» ثم «التشغيل على أي حال».",
      winZipTitle: "البديل: الأرشيف ZIP",
      winZipBody: "فك الضغط ثم شغّل FocusPlus.exe من المجلد الناتج:",
      debTitle: "Debian / Ubuntu (64-بت)",
      debStep1: "نزّل FocusPlus-linux-x64.deb.",
      debStep2: "ثبّت الحزمة مع تبعياتها:",
      debStep3: "شغّل التطبيق:",
      debStep4: "تحقق من البصمة (اختياري):",
      tarTitle: "أرشيف Linux (64-بت)",
      tarStep1: "نزّل FocusPlus-linux-x64.tar.gz.",
      tarStep2: "استخرج الأرشيف:",
      tarStep3: "ثبّت للمستخدم الحالي:",
      tarStep4: "أضف ~/.local/bin إلى PATH إن لزم، ثم شغّل:",
      tarStep5: "تحقق من البصمة (اختياري):",
      installFootnote: "كل الملفات وبصماتها متاحة أيضاً في صفحة الإصدارات على GitHub.",
      firstRunKicker: "البدء",
      firstRunTitle: "أول تشغيل",
      firstRunIntro: "تُنشأ قاعدة البيانات محلياً عند أول فتح. لا اتصال بالإنترنت مطلوب.",
      loginTitle: "الحساب الافتراضي",
      loginUserLabel: "اسم المستخدم:",
      loginPassLabel: "كلمة المرور:",
      changeTitle: "تغيير إلزامي لكلمة المرور",
      changeBody: "يفرض التطبيق تغيير كلمة المرور عند أول دخول. غيّرها قبل أي استخدام فعلي.",
      envTitle: "قبل النشر",
      envBody: "يمكن تعيين المتغير <code>FOCUS_ADMIN_PASSWORD</code> قبل أول تشغيل لتفادي كلمة المرور الافتراضية. لا تكتب كلمة المرور في ملفات المشروع.",
      dataTitle: "مجلد البيانات",
      dataBody: "قاعدة focus-attendance.db ومجلد Backups وملفات السجل تُخزَّن في:",
      dataWinLabel: "Windows",
      dataLinuxLabel: "Linux",
      dataNote: "على Linux يُحترم XDG_DATA_HOME إن كان معرّفاً. لفتح المجلد:",
      devicesKicker: "الأجهزة",
      devicesTitle: "إعداد جهاز ZKTeco",
      devicesIntro: "يوصل التطبيق بالأجهزة مباشرة عبر الشبكة المحلية، دون SDK أو خدمة وسيطة.",
      devStep1Title: "نفس الشبكة المحلية",
      devStep1Body: "وصّل الحاسوب والجهاز بنفس LAN. المنفذ الافتراضي TCP 4370.",
      devStep2Title: "كلمة مرور الاتصال",
      devStep2Body: "إن كان الجهاز محمياً، أدخل CommKey الرقمي. تُخزَّن الكلمة لكل جهاز، ويظهر الجهاز بحالة «مقفل — يطلب كلمة مرور» عند غيابها.",
      devStep3Title: "الاكتشاف من التطبيق",
      devStep3Body: "افتح «الأجهزة» ثم «فحص الشبكة (4370)»، أو أضف الجهاز بعنوان IP. الحالات المعروضة: مُتحقق، كلمة مرور مطلوبة، غير متحقق، غير متصل.",
      probeTitle: "تشخيص سطر الأوامر: zk-probe",
      probeBody: "أداة التشخيص مضمّنة في المستودع وتتطلب .NET 10 SDK. من جذر المستودع:",
      probeNote: "لا يخترع التطبيق أجهزة: نتيجة فحص فارغة نتيجة صحيحة.",
      verifiedTitle: "مثال جهاز تم التحقق منه",
      verifiedBody: "UF100Plus-S · البرنامج الثابت 6.60 · المنفذ 4370 · 4 مستخدمين · 22 تسجيلاً. القيم التقنية تبقى باتجاه LTR داخل الواجهة العربية.",
      reqKicker: "المتطلبات",
      reqTitle: "متطلبات التشغيل",
      reqOsTitle: "أنظمة التشغيل",
      reqOsWin: "Windows 10 أو 11، 64-بت",
      reqOsLinux: "Ubuntu 22.04+ أو Debian 12+، 64-بت (glibc)",
      reqOsMac: "macOS غير مشمول في إصدار v1.1.1",
      reqHwTitle: "العتاد",
      reqHwRam: "ذاكرة 4 غيغابايت على الأقل",
      reqHwDisk: "500 ميغابايت مساحة حرة",
      reqHwDisplay: "دقة 1024×768 أو أعلى",
      reqNetTitle: "الشبكة",
      reqNetBody: "وصول LAN إلى الأجهزة على TCP 4370. لا حاجة إلى إنترنت بعد التثبيت.",
      reqDotnet: "لا حاجة لتثبيت .NET: الحزم مستقلة.",
      reqIcu: "على Linux، توفر الحزمة .deb متطلبات ICU وOpenSSL تلقائياً؛ مستخدمو الأرشيف يحتاجون الحزم النظامية المعتادة.",
      limitsKicker: "الشفافية",
      limitsTitle: "قيود معروفة في v1.1.1",
      limitsIntro: "هذه العناصر غير منفّذة بعد. نذكرها بوضوح بدل الادعاء بها.",
      limitBadge: "قريباً",
      limit1Title: "تجميع الفروع: حزم .fpcpkg",
      limit1Body: "تصدير/استيراد حزم التجميع بين مواقع OPGI ومقر المديرية غير منفّذ بعد. المواصفات موجودة في docs/SPEC.md، والتنفيذ لاحق.",
      limit2Title: "التحديث التلقائي للمثبّتات",
      limit2Body: "لا يوجد تحديث ذاتي في v1.1.1. لترقية نسخة، نزّل الحزمة الجديدة وثبّتها فوق القديمة؛ تبقى البيانات في مجلد المستخدم.",
      limit3Title: "شاشة الامتثال ANPDP",
      limit3Body: "تسجيل رقم تصريح ANPDP وحجب المعالجة البيومترية قبل التصريح غير منفّذ بعد. تُدار هذه الخطوة حالياً خارج التطبيق.",
      limit4Title: "مدققات الحدود القانونية الجزائرية",
      limit4Body: "فرض حدود 40 ساعة أسبوعياً، 12 ساعة يومياً، وسقف الساعات الإضافية غير منفّذ في هذا الإصدار. القيم إعدادات افتراضية ويجب أن تتحقق منها الموارد البشرية والقانونية.",
      limitsOutro: "ستُحدَّث هذه الصفحة عند توفر هذه الوظائف.",
      footerTagline: "FocusPlus — نظام الحضور البيومتري لديوان الترقية والتسيير العقاري بالمسيلة.",
      footerLinksTitle: "الروابط",
      footerRepo: "المستودع على GitHub",
      footerDocs: "التوثيق",
      footerTop: "العودة إلى الأعلى",
      footerInfoTitle: "معلومات",
      footerLicense: "الترخيص: جميع الحقوق محفوظة — ديوان الترقية والتسيير العقاري بالمسيلة. لا يوجد ملف LICENSE منشور بعد.",
      footerPrivacy: "لا ملفات تعريف ارتباط ولا أدوات تتبع. يُحفظ اختيار اللغة محلياً في متصفحك فقط.",
      footerMeta: "صفحة ثابتة، دون أدوات تتبع."
    },
    fr: {
      pageTitle: "FocusPlus — Pointage biométrique | OPGI M'Sila",
      metaDescription: "Pointage biométrique pour l'OPGI M'Sila : fonctionne hors ligne, base SQLite locale par poste, interface arabe RTL et française LTR.",
      skip: "Aller au contenu",
      brandSub: "Pointage biométrique — OPGI M'Sila",
      navLabel: "Navigation principale",
      navFeatures: "Fonctionnalités",
      navInstall: "Installation",
      navFirstRun: "Premier lancement",
      navDevices: "Terminaux",
      navRequirements: "Configuration",
      navLimitations: "Limites",
      langGroup: "Choix de la langue",
      heroKicker: "Office de promotion et de gestion immobilière — wilaya de M'Sila",
      versionLabel: "Version",
      heroLead: "Le pointage biométrique de l'OPGI M'Sila : fonctionne hors ligne, base SQLite locale sur chaque poste, interface complète en arabe (RTL) et en français (LTR).",
      dlWindows: "Télécharger pour Windows",
      dlWindowsSub: "Installateur 64 bits",
      dlWindowsZip: "Archive ZIP",
      dlLinux: "Télécharger pour Linux",
      dlLinuxSub: "Paquet .deb ou archive",
      dlLinuxTar: "Archive .tar.gz",
      sizeNote: "Paquets autonomes d'environ 100 Mo — aucune installation de .NET requise.",
      checksumLabel: "Sommes SHA-256 :",
      panelTitle: "Terminal vérifié",
      panelSite: "Site OPGI M'Sila",
      panelModel: "Modèle",
      panelSerial: "N° de série",
      panelFirmware: "Firmware",
      panelUsers: "Utilisateurs",
      panelPunches: "Pointages",
      panelFoot: "Protocole natif TCP 4370 · aucune DLL tierce",
      featuresKicker: "Fonctionnalités",
      featuresTitle: "Un système de présence complet, entièrement local",
      featuresIntro: "Cinq espaces de travail : tableau de bord, terminaux, employés, présence, paramètres. Aucun compte cloud, aucun serveur central dans cette version.",
      feat1Title: "Employés et organisation",
      feat1Body: "Dossiers employés, matricules, services et horaires. Archivage au lieu de suppression définitive ; une base neuve démarre vide : 0 employé, 0 terminal, 0 pointage, avec seulement le socle OPGI initialisé.",
      feat2Title: "Terminaux ZKTeco natifs",
      feat2Body: "Protocole TCP 4370 pur, découverte du LAN, états explicites (vérifié, clé requise, non vérifié, hors ligne), synchronisation d'horloge et extraction des pointages sans doublons.",
      feat3Title: "Présence et exceptions",
      feat3Body: "Feuilles de 7 jours et mensuelles, retards, absences et heures supplémentaires, vendredi au repos par défaut, corrections manuelles tracées dans l'audit.",
      feat4Title: "Sauvegardes quotidiennes",
      feat4Body: "Une sauvegarde quotidienne vérifiée via VACUUM INTO, avec conservation des 30 dernières copies quotidiennes et de 12 ancres mensuelles ; restauration précédée d'une copie de sécurité.",
      feat5Title: "Local d'abord, bilingue",
      feat5Body: "SQLite sur chaque poste, sans cloud ni serveur. Bascule complète arabe RTL / français LTR, les adresses, chiffres et valeurs techniques restant en LTR.",
      installKicker: "Installation",
      installTitle: "Installez FocusPlus sur votre poste",
      installIntro: "Choisissez le paquet adapté. Tous les paquets sont autonomes et incluent l'environnement .NET nécessaire.",
      winTitle: "Windows 10 / 11 (64 bits)",
      winStep1: "Téléchargez FocusPlus-windows-x64-setup.exe via les boutons ci-dessus.",
      winStep2: "Lancez l'installateur et suivez les étapes.",
      winStep3: "Vérifiez l'empreinte (facultatif) puis comparez avec SHA256SUMS.txt :",
      winStep4: "Lancez FocusPlus depuis le menu Démarrer.",
      winSmartTitle: "Note SmartScreen",
      winSmartBody: "La build actuelle n'est pas signée numériquement. Windows peut afficher « Windows a protégé votre PC » : cliquez sur « Informations complémentaires » puis « Exécuter quand même ».",
      winZipTitle: "Alternative : archive ZIP",
      winZipBody: "Décompressez l'archive puis lancez FocusPlus.exe depuis le dossier obtenu :",
      debTitle: "Debian / Ubuntu (64 bits)",
      debStep1: "Téléchargez FocusPlus-linux-x64.deb.",
      debStep2: "Installez le paquet avec ses dépendances :",
      debStep3: "Lancez l'application :",
      debStep4: "Vérifiez l'empreinte (facultatif) :",
      tarTitle: "Archive Linux (64 bits)",
      tarStep1: "Téléchargez FocusPlus-linux-x64.tar.gz.",
      tarStep2: "Extrayez l'archive :",
      tarStep3: "Installez pour l'utilisateur courant :",
      tarStep4: "Ajoutez ~/.local/bin au PATH si nécessaire, puis lancez :",
      tarStep5: "Vérifiez l'empreinte (facultatif) :",
      installFootnote: "Tous les fichiers et leurs empreintes sont aussi disponibles sur la page Releases de GitHub.",
      firstRunKicker: "Démarrage",
      firstRunTitle: "Premier lancement",
      firstRunIntro: "La base de données est créée localement au premier lancement. Aucune connexion Internet n'est requise.",
      loginTitle: "Compte par défaut",
      loginUserLabel: "Utilisateur :",
      loginPassLabel: "Mot de passe :",
      changeTitle: "Changement de mot de passe obligatoire",
      changeBody: "L'application impose un changement de mot de passe à la première connexion. Modifiez-le avant toute utilisation réelle.",
      envTitle: "Avant le déploiement",
      envBody: "La variable <code>FOCUS_ADMIN_PASSWORD</code> peut être définie avant le premier lancement pour éviter le mot de passe par défaut. N'écrivez jamais le mot de passe dans les fichiers du projet.",
      dataTitle: "Dossier de données",
      dataBody: "La base focus-attendance.db, le dossier Backups et les journaux sont stockés dans :",
      dataWinLabel: "Windows",
      dataLinuxLabel: "Linux",
      dataNote: "Sous Linux, XDG_DATA_HOME est respecté s'il est défini. Pour ouvrir le dossier :",
      devicesKicker: "Terminaux",
      devicesTitle: "Configurer un terminal ZKTeco",
      devicesIntro: "L'application joint les terminaux directement sur le réseau local, sans SDK ni service intermédiaire.",
      devStep1Title: "Même réseau local",
      devStep1Body: "Connectez le poste et le terminal au même LAN. Le port par défaut est TCP 4370.",
      devStep2Title: "Clé de communication",
      devStep2Body: "Si le terminal est protégé, saisissez la CommKey numérique. La clé est stockée par terminal ; sans elle, le terminal apparaît comme « Verrouillé — code requis ».",
      devStep3Title: "Découverte depuis l'application",
      devStep3Body: "Ouvrez « Terminaux » puis « Scanner le LAN (4370) », ou ajoutez le terminal par adresse IP. États affichés : vérifié, clé requise, non vérifié, hors ligne.",
      probeTitle: "Diagnostic en ligne de commande : zk-probe",
      probeBody: "L'outil de diagnostic est fourni dans le dépôt et requiert le SDK .NET 10. Depuis la racine du dépôt :",
      probeNote: "L'outil n'invente aucun terminal : un scan vide est un résultat valide.",
      verifiedTitle: "Exemple de terminal vérifié",
      verifiedBody: "UF100Plus-S · firmware 6.60 · port 4370 · 4 utilisateurs · 22 pointages. Les valeurs techniques restent en LTR dans l'interface arabe.",
      reqKicker: "Configuration requise",
      reqTitle: "Ce qu'il faut pour exécuter FocusPlus",
      reqOsTitle: "Systèmes",
      reqOsWin: "Windows 10 ou 11, 64 bits",
      reqOsLinux: "Ubuntu 22.04+ ou Debian 12+, 64 bits (glibc)",
      reqOsMac: "macOS n'est pas fourni dans la version v1.1.1",
      reqHwTitle: "Matériel",
      reqHwRam: "4 Go de RAM minimum",
      reqHwDisk: "500 Mo d'espace libre",
      reqHwDisplay: "Résolution 1024×768 ou supérieure",
      reqNetTitle: "Réseau",
      reqNetBody: "Accès LAN aux terminaux sur TCP 4370. Aucun Internet requis après l'installation.",
      reqDotnet: "Aucune installation de .NET : les paquets sont autonomes.",
      reqIcu: "Sous Linux, le paquet .deb tire les dépendances ICU et OpenSSL ; les utilisateurs de l'archive ont besoin des paquets système habituels.",
      limitsKicker: "Transparence",
      limitsTitle: "Limites connues de la v1.1.1",
      limitsIntro: "Ces éléments ne sont pas encore implémentés. Nous les indiquons clairement plutôt que de les revendiquer.",
      limitBadge: "Bientôt",
      limit1Title: "Consolidation des branches : paquets .fpcpkg",
      limit1Body: "L'export/import des paquets de consolidation entre sites OPGI et le siège n'est pas encore implémenté. La spécification existe dans docs/SPEC.md ; l'implémentation viendra plus tard.",
      limit2Title: "Mise à jour automatique des installateurs",
      limit2Body: "Aucune mise à jour automatique en v1.1.1. Pour mettre à niveau, téléchargez le nouveau paquet et installez-le par-dessus l'ancien ; les données restent dans le dossier utilisateur.",
      limit3Title: "Écran de conformité ANPDP",
      limit3Body: "L'enregistrement du récépissé ANPDP et le blocage du traitement biométrique avant déclaration ne sont pas encore implémentés. Cette étape est gérée hors application pour l'instant.",
      limit4Title: "Validateurs des limites légales algériennes",
      limit4Body: "L'application n'applique pas encore les plafonds de 40 h/semaine, 12 h/jour et le plafond des heures supplémentaires. Ce sont des valeurs par défaut à valider par les RH et le service juridique.",
      limitsOutro: "Cette page sera mise à jour lorsque ces fonctions seront disponibles.",
      footerTagline: "FocusPlus — pointage biométrique pour l'OPGI M'Sila.",
      footerLinksTitle: "Liens",
      footerRepo: "Dépôt GitHub",
      footerDocs: "Documentation",
      footerTop: "Haut de page",
      footerInfoTitle: "Informations",
      footerLicense: "Licence : tous droits réservés — OPGI M'Sila. Aucun fichier LICENSE n'est encore publié.",
      footerPrivacy: "Aucun cookie, aucun traceur. Le choix de langue est mémorisé localement dans votre navigateur uniquement.",
      footerMeta: "Page statique, sans outil de suivi."
    }
  };

  function storedLanguage() {
    try {
      var value = window.localStorage.getItem(STORAGE_KEY);
      return value === "ar" || value === "fr" ? value : null;
    } catch (error) {
      return null;
    }
  }

  function applyLanguage(language, persist) {
    var lang = language === "fr" ? "fr" : "ar";
    var dictionary = I18N[lang];
    var fallback = I18N.ar;

    document.documentElement.lang = lang;
    document.documentElement.dir = lang === "ar" ? "rtl" : "ltr";

    document.querySelectorAll("[data-i18n]").forEach(function (element) {
      var key = element.getAttribute("data-i18n");
      var value = dictionary[key] || fallback[key];
      if (typeof value === "string") {
        element.textContent = value;
      }
    });

    document.querySelectorAll("[data-i18n-html]").forEach(function (element) {
      var key = element.getAttribute("data-i18n-html");
      var value = dictionary[key] || fallback[key];
      if (typeof value === "string") {
        element.innerHTML = value;
      }
    });

    document.querySelectorAll("[data-i18n-aria]").forEach(function (element) {
      var key = element.getAttribute("data-i18n-aria");
      var value = dictionary[key] || fallback[key];
      if (typeof value === "string") {
        element.setAttribute("aria-label", value);
      }
    });

    document.querySelectorAll(".lang-switch button").forEach(function (button) {
      button.setAttribute("aria-pressed", button.getAttribute("data-lang") === lang ? "true" : "false");
    });

    document.querySelectorAll("[data-version]").forEach(function (element) {
      element.textContent = "v" + APP_VERSION;
    });

    document.title = dictionary.pageTitle;
    var description = document.querySelector('meta[name="description"]');
    if (description) {
      description.setAttribute("content", dictionary.metaDescription);
    }

    if (persist) {
      try {
        window.localStorage.setItem(STORAGE_KEY, lang);
      } catch (error) {
        /* Storage can be unavailable in private mode; the language still applies for this page. */
      }
    }
  }

  document.addEventListener("DOMContentLoaded", function () {
    document.querySelectorAll(".lang-switch button").forEach(function (button) {
      button.addEventListener("click", function () {
        applyLanguage(button.getAttribute("data-lang"), true);
      });
    });

    applyLanguage(storedLanguage() || "ar", false);
  });
})();
