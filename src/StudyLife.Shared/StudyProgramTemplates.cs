// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Shared.Grading;

namespace StudyLife.Shared;

/// <summary>An elective group of a <see cref="StudyProgramTemplate"/>: at most <paramref name="EctsQuota"/>
/// ECTS of its courses count towards the degree.</summary>
public sealed record StudyProgramTemplateGroup(string Name, int EctsQuota);

/// <summary>
/// One course of a <see cref="StudyProgramTemplate"/>. <paramref name="LegacyId"/> is the course id
/// the course had while this template was the built-in programme of the app (ids 1-62, shared by
/// every user). It exists only so the upgrade of existing data (BuiltInProgrammeUpgrade) and the
/// import of an old backup can map those ids onto the user's own copy; a new copy never uses it.
/// </summary>
public sealed record StudyProgramTemplateCourse(
    int? LegacyId,
    int Semester,
    string Name,
    string Code,
    string Color,
    string Icon,
    int Ects,
    string? Group,
    IReadOnlyList<string> Topics);

/// <summary>
/// A ready-made study programme a user can start from ("start from template"): creating one makes
/// an ordinary programme of the user's own (StudyPrograms/CourseGroups/CustomCourses rows), which
/// they can then edit, archive and delete like any other. A template is never referenced after the
/// copy is made - nothing points back at it. It carries the grading scheme of its country
/// (<see cref="Scheme"/>); the copy stores that scheme as its own.
/// </summary>
public sealed record StudyProgramTemplate(
    string Key,
    string Name,
    IReadOnlyList<StudyProgramTemplateGroup> Groups,
    IReadOnlyList<StudyProgramTemplateCourse> Courses,
    GradingScheme Scheme)
{
    /// <summary>The create request that makes a user's copy - the same request (and the same
    /// validation) a programme built by hand goes through.</summary>
    public CreateStudyProgramRequestDto ToCreateRequest() => new()
    {
        Name = Name,
        GradingScheme = Scheme,
        Groups = Groups.Select(g => new CreateStudyProgramGroupDto { Name = g.Name, EctsQuota = g.EctsQuota }).ToList(),
        Courses = Courses.Select(c => new CreateStudyProgramCourseDto
        {
            Semester = c.Semester,
            Name = c.Name,
            Code = c.Code,
            Color = c.Color,
            Icon = c.Icon,
            Ects = c.Ects,
            Group = c.Group,
            Topics = c.Topics.ToList(),
        }).ToList(),
    };

    /// <summary>Creditable ECTS of the programme (elective groups count with their quota) - the
    /// figure the template picker shows, computed by the same rule as every other programme.</summary>
    public int TotalEcts => CourseCatalog.CalcTotalEcts(
        Courses.Select(c => new CourseDto { Ects = c.Ects, Group = c.Group }),
        Groups.ToDictionary(g => g.Name, g => g.EctsQuota));

    public StudyProgramTemplateDto ToDto() => new()
    {
        Key = Key,
        Name = Name,
        CourseCount = Courses.Count,
        SemesterCount = Courses.Select(c => c.Semester).Distinct().Count(),
        TotalEcts = TotalEcts,
    };
}

/// <summary>
/// The study programme templates of the app - the ONE place their content lives. Today there is one:
/// the developer's own degree, which used to be hard-coded as the built-in programme every user
/// shared (CourseCatalog.AppliedAICourses, course ids 1-62). Since it moved into the database as a
/// per-user copy, it is offered here as a template, used by "start from template", by the demo and
/// sample data, by the one-time upgrade of existing users and by the import of an old backup.
/// </summary>
public static class StudyProgramTemplates
{
    /// <summary>Key of the Applied Artificial Intelligence degree (the former built-in programme).</summary>
    public const string AppliedAiKey = "applied-ai";

    private const string ElectivesA = "Wahlpflichtmodule A (5 ECTS)";
    private const string ElectivesB = "Wahlpflichtmodule B (10 ECTS)";
    private const string ElectivesC = "Wahlpflichtmodule C (10 ECTS)";
    private const string ElectivesD = "Wahlpflichtmodule D (30 ECTS)";

    private static StudyProgramTemplateCourse Course(int legacyId, int semester, string name, string code, string color,
        string icon, int ects, string? group, params string[] topics) =>
        new(legacyId, semester, name, code, color, icon, ects, group, topics);

    /// <summary>
    /// Applied Artificial Intelligence (B.Sc., 180 ECTS). Course content, colours, icons and the
    /// elective-group quotas are exactly the former built-in programme; the legacy ids are its old
    /// course ids.
    /// </summary>
    public static readonly StudyProgramTemplate AppliedAi = new(
        AppliedAiKey,
        "Applied Artificial Intelligence",
        new StudyProgramTemplateGroup[]
        {
            new(ElectivesA, 5),
            new(ElectivesB, 10),
            new(ElectivesC, 10),
            new(ElectivesD, 30),
        },
        new[]
        {
            // Semester 1
            Course(1, 1, "Artificial Intelligence", "AI-101", "#6C5CE7", "✦", 5, null, "KI-Grundlagen", "Suchalgorithmen", "Wissensrepräsentation", "Planung", "KI-Überblick"),
            Course(2, 1, "Einführung in die Programmierung mit Python", "PY-101", "#00B894", "🐍", 5, null, "Syntax", "Datentypen", "Kontrollstrukturen", "Funktionen", "OOP-Grundlagen"),
            Course(3, 1, "Mathematik: Analysis", "MA-101", "#0984E3", "∫", 5, null, "Grenzwerte", "Ableitungen", "Integrale", "Reihen", "Differentialgleichungen"),
            Course(4, 1, "Einführung in das wissenschaftliche Arbeiten für IT und Technik", "WA-101", "#FDCB6E", "📄", 5, null, "Literaturrecherche", "Zitieren", "Methodologie", "Wissenschaftstheorie", "Schreiben"),
            Course(5, 1, "Projekt: Objektorientierte und funktionale Programmierung mit Python", "PY-102P", "#E17055", "⚙", 5, null, "OOP", "Funktionale Programmierung", "Lambda", "Dekoratoren", "Projektarbeit"),
            // Semester 2
            Course(6, 2, "Mathematik: Lineare Algebra", "MA-201", "#6C5CE7", "∑", 5, null, "Vektoren", "Matrizen", "Eigenwerte", "Lineare Gleichungssysteme", "Transformationen"),
            Course(7, 2, "Statistik - Wahrscheinlichkeit und deskriptive Statistik", "ST-201", "#00B894", "📊", 5, null, "Wahrscheinlichkeit", "Verteilungen", "Mittelwert", "Varianz", "Visualisierung"),
            Course(8, 2, "Statistik - Induktive Statistik", "ST-202", "#0984E3", "📈", 5, null, "Hypothesentests", "Konfidenzintervalle", "Regression", "ANOVA", "Schätzung"),
            Course(9, 2, "Cloud Computing", "CC-201", "#FDCB6E", "☁", 5, null, "AWS", "Azure", "GCP", "Serverless", "IaaS / PaaS / SaaS"),
            Course(10, 2, "Projekt: Cloud Programming", "CC-202P", "#E17055", "🚀", 5, null, "Cloud-Architektur", "Deployment", "Container", "CI/CD", "Projektarbeit"),
            // Semester 3
            Course(11, 3, "Maschinelles Lernen - Supervised Learning", "ML-301", "#E84393", "🤖", 5, null, "Regression", "Klassifikation", "SVM", "Decision Trees", "Evaluation"),
            Course(12, 3, "Maschinelles Lernen - Unsupervised Learning und Feature Engineering", "ML-302", "#A29BFE", "🔍", 5, null, "Clustering", "PCA", "Dimensionsreduktion", "Feature Engineering", "Anomalieerkennung"),
            Course(13, 3, "Neuronale Netze und Deep Learning", "DL-301", "#6C5CE7", "🧠", 5, null, "Neuronale Netze", "CNN", "RNN", "Backpropagation", "Frameworks"),
            Course(14, 3, "Einführung in Computer Vision", "CV-301", "#00CEC9", "👁", 5, null, "Bildverarbeitung", "Objekterkennung", "Segmentierung", "OpenCV", "GANs"),
            Course(15, 3, "Projekt: Computer Vision", "CV-302P", "#55EFC4", "📷", 5, null, "Computer-Vision-Projekt", "Datenpipeline", "Modelltraining", "Deployment", "Präsentation"),
            // Semester 4
            Course(16, 4, "Einführung in das Reinforcement Learning", "RL-401", "#E17055", "🎮", 5, null, "MDP", "Q-Learning", "Policy Gradient", "Actor-Critic", "OpenAI Gym"),
            Course(17, 4, "Einführung in Datenschutz und IT-Sicherheit", "DS-401", "#FDCB6E", "🔒", 5, null, "DSGVO", "IT-Sicherheit", "Kryptographie", "Angriffe", "Datenschutzrecht"),
            Course(18, 4, "Ethische und rechtliche Aspekte in der KI", "ET-401", "#FD79A8", "⚖", 5, null, "KI-Ethik", "Bias & Fairness", "Regulierung", "Verantwortung", "Erklärbarkeit"),
            Course(19, 4, "Einführung in NLP", "NLP-401", "#00B894", "💬", 5, null, "Tokenisierung", "Embeddings", "BERT", "GPT", "Sentiment-Analyse"),
            Course(20, 4, "Projekt: NLP", "NLP-402P", "#0984E3", "✍", 5, null, "NLP-Projekt", "Sprachmodelle", "Fine-Tuning", "Evaluation", "Präsentation"),
            // Semester 5
            Course(21, 5, "Projekt: Edge AI", "EA-501P", "#6C5CE7", "⚡", 5, null, "Edge Computing", "TinyML", "Embedded AI", "Optimierung", "Deployment"),
            Course(22, 5, "Seminar: Ethische Innovation", "EI-501", "#A29BFE", "◌", 5, null, "Innovationsethik", "Nachhaltigkeit", "Gesellschaft & Technik", "Diskurs", "Seminar"),
            // Semester 5 - elective group A
            Course(24, 5, "Einführung in die Robotik", "RO-501", "#E17055", "🦾", 5, ElectivesA, "Roboterkinematik", "Sensorik", "Aktuatoren", "Programmierung", "ROS"),
            Course(25, 5, "Mechanik - Kinematik", "MK-501", "#00CEC9", "⚙", 5, ElectivesA, "Kinematik", "Dynamik", "Starrkörper", "Bewegungsgleichungen", "Simulation"),
            Course(26, 5, "Augmented, Mixed, und Virtual Reality", "XR-501", "#6C5CE7", "🥽", 5, ElectivesA, "AR", "VR", "MR", "Unity", "Interaktion"),
            Course(27, 5, "Data Engineering", "DE-501", "#00B894", "🔧", 5, ElectivesA, "Datenpipelines", "ETL", "Spark", "Kafka", "Datenarchitektur"),
            Course(28, 5, "IT-Architekturmanagement", "AM-501", "#0984E3", "🏗", 5, ElectivesA, "Enterprise Architecture", "TOGAF", "Microservices", "Systemdesign", "Governance"),
            Course(29, 5, "Ethik und Nachhaltigkeit in der IT", "EN-501", "#FDCB6E", "🌱", 5, ElectivesA, "IT-Ethik", "Green IT", "Nachhaltigkeit", "Gesellschaft", "Verantwortung"),
            Course(30, 5, "Data Quality and Data Wrangling", "DQ-501", "#55EFC4", "🧹", 5, ElectivesA, "Datenqualität", "Bereinigung", "Transformation", "Validierung", "Profiling"),
            Course(31, 5, "Fertigungsverfahren Industrie 4.0", "FI-501", "#E84393", "🏭", 5, ElectivesA, "Industrie 4.0", "Fertigung", "CPS", "IoT", "Smart Factory"),
            // Semester 5 - elective group B
            Course(33, 5, "Embedded Systems", "ES-501", "#D63031", "💾", 5, ElectivesB, "Mikrocontroller", "RTOS", "Hardware-Programmierung", "Interrupts", "Peripherie"),
            Course(34, 5, "User Experience", "UX-501", "#FD79A8", "🎨", 5, ElectivesB, "UX-Design", "Usability", "Prototyping", "User Research", "Evaluation"),
            Course(35, 5, "UX-Projekt", "UX-502P", "#E84393", "🖌", 5, ElectivesB, "UX-Projekt", "Gestaltung", "Testing", "Iteration", "Präsentation"),
            Course(36, 5, "Project: AWS - Cloud Essentials", "AWS-501P", "#FDCB6E", "☁", 5, ElectivesB, "AWS Grundlagen", "EC2", "S3", "IAM", "Netzwerk"),
            Course(37, 5, "Project: AWS - Cloud Advanced", "AWS-502P", "#E17055", "🚀", 5, ElectivesB, "AWS Advanced", "Lambda", "RDS", "CloudFormation", "Security"),
            Course(38, 5, "Experience Psychology", "EP-501", "#A29BFE", "🧠", 5, ElectivesB, "Wahrnehmung", "Kognition", "Emotion", "User Behavior", "Motivation"),
            Course(39, 5, "Human-Computer Interaction", "HCI-501", "#00CEC9", "🖥", 5, ElectivesB, "Interaktionsdesign", "Accessibility", "Evaluation", "Menüführung", "Gestaltgesetze"),
            Course(40, 5, "Business Intelligence", "BI-501", "#00B894", "📊", 5, ElectivesB, "BI-Grundlagen", "Data Warehouse", "Dashboards", "KPIs", "Reporting"),
            Course(41, 5, "Projekt Business Intelligence", "BI-502P", "#55EFC4", "📈", 5, ElectivesB, "BI-Projekt", "Analyse", "Visualisierung", "Reporting", "Präsentation"),
            Course(42, 5, "Mobile Robotik", "MR-501", "#0984E3", "🤖", 5, ElectivesB, "Autonome Systeme", "Navigation", "SLAM", "Pfadplanung", "Sensorfusion"),
            Course(43, 5, "Projekt: X-Reality", "XR-502P", "#6C5CE7", "🌐", 5, ElectivesB, "XR-Projekt", "AR/VR-Entwicklung", "3D-Modellierung", "Interaktion", "Präsentation"),
            Course(44, 5, "Automatisierung und Robotics", "AR-501", "#E17055", "⚙", 5, ElectivesB, "Automatisierung", "SPS", "Roboterprogrammierung", "Industrie 4.0", "Aktorik"),
            Course(45, 5, "Digitale Signalverarbeitung", "DSV-501", "#0984E3", "📡", 5, ElectivesB, "Fourier-Transformation", "Filter", "Abtastung", "FFT", "Signalanalyse"),
            Course(46, 5, "Sensorik", "SE-501", "#00B894", "📡", 5, ElectivesB, "Sensortechnologie", "Messtechnik", "Kalibrierung", "IoT-Sensoren", "Datenerfassung"),
            Course(47, 5, "Datenmodellierung und Datenbanksysteme", "DB-501", "#6C5CE7", "🗄", 5, ElectivesB, "ER-Modell", "Normalisierung", "SQL", "NoSQL", "Datenbankdesign"),
            Course(48, 5, "Big-Data-Technologien", "BD-501", "#D63031", "💾", 5, ElectivesB, "Hadoop", "Spark", "Datenströme", "Skalierung", "Big-Data-Architektur"),
            // Semester 6
            Course(49, 6, "Model Engineering", "ME-601", "#E84393", "🔧", 5, null, "MLOps", "Modellversionierung", "Monitoring", "Reproduzierbarkeit", "Deployment"),
            Course(50, 6, "Bachelorarbeit", "BA-601", "#E17055", "📝", 10, null, "Forschungsfrage", "Methodologie", "Implementierung", "Evaluation", "Abgabe"),
            // Semester 6 - elective group C
            Course(52, 6, "Studium Generale I", "SG-601", "#00CEC9", "📖", 5, ElectivesC, "Fächerübergreifend", "Allgemeinbildung", "Soft Skills", "Interdisziplinär"),
            Course(53, 6, "Studium Generale II", "SG-602", "#55EFC4", "📖", 5, ElectivesC, "Fächerübergreifend", "Allgemeinbildung", "Soft Skills", "Interdisziplinär"),
            // Semester 6 - elective group D
            Course(55, 6, "Praktikum: Bachelor Data Science und KI", "PR-601", "#FDCB6E", "🏢", 30, ElectivesD, "Praxisprojekt", "Unternehmen", "Data Science", "KI", "Abschlusspräsentation"),
            Course(56, 6, "Kollaboratives Arbeiten", "KA-601", "#00B894", "🤝", 5, ElectivesD, "Teamwork", "Agile", "Kommunikation", "Kollaboration", "Projektmanagement"),
            Course(57, 6, "Projekt: KI-Exzellenz mit kreativen Prompt-Techniken", "PT-601P", "#A29BFE", "💡", 5, ElectivesD, "Prompt Engineering", "Generative KI", "Kreativität", "LLMs", "Projektarbeit"),
            Course(58, 6, "Digitale Business-Modelle", "BM-601", "#0984E3", "💼", 5, ElectivesD, "Geschäftsmodelle", "Digitalisierung", "Plattformökonomie", "Innovation", "Strategie"),
            Course(59, 6, "Projekt: Digitale Business-Modelle", "BM-602P", "#6C5CE7", "💼", 5, ElectivesD, "Business-Modell-Projekt", "Geschäftskonzept", "Pitch", "Umsetzung", "Präsentation"),
            Course(60, 6, "Projekt: Generative KI im Unternehmenskontext", "GK-601P", "#FD79A8", "🤖", 5, ElectivesD, "Generative KI", "Unternehmensanwendung", "LLMs", "Integration", "Projektarbeit"),
            Course(61, 6, "Personal Skills", "PS-601", "#55EFC4", "🌟", 5, ElectivesD, "Soft Skills", "Kommunikation", "Zeitmanagement", "Präsentation", "Persönlichkeit"),
            Course(62, 6, "Projekt: AI Fluency - Einführung in die generative KI", "AF-601P", "#E84393", "🤖", 5, ElectivesD, "AI Fluency", "Generative KI", "Grundlagen", "Anwendung", "Projektarbeit"),
        },
        // The developer's own degree is a German one.
        GradingPresets.Germany);

    /// <summary>Every template, in the order the template picker lists them.</summary>
    public static readonly IReadOnlyList<StudyProgramTemplate> All = new[] { AppliedAi };

    /// <summary>The template with <paramref name="key"/> (ordinal, case-insensitive), or null.</summary>
    public static StudyProgramTemplate? Find(string? key) =>
        All.FirstOrDefault(t => string.Equals(t.Key, key?.Trim(), StringComparison.OrdinalIgnoreCase));
}
