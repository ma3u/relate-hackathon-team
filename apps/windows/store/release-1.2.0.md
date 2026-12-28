# Klarbefund for Windows 1.2.0

A maintenance release: the parts from Microsoft that the app carries with it are supported versions again ([issue #107](https://github.com/ma3u/relate-hackathon-team/issues/107)). It comes after [1.1.0](release-1.1.0.md).

## What's new (Partner Center, "What's new in this version")

**English**

```text
Klarbefund now uses current versions of the Microsoft components it is built on, so it gets security updates again. Your health graph and your pairing stay as they are.
```

**Deutsch**

```text
Klarbefund nutzt jetzt aktuelle Versionen der Microsoft-Komponenten, auf denen es aufbaut, und erhält damit wieder Sicherheitsupdates. Ihr Gesundheitsgraph und Ihre Kopplung bleiben, wie sie sind.
```

If 1.1.0 was never submitted, put its text in front: this version contains it.

## Store description: the notice

Put the text from [`docs/STORE_NOTICE.md`](../../../docs/STORE_NOTICE.md) at the top of the description in both languages. It can go in before this version, without a new package.

## Steps

As for [1.1.0](release-1.1.0.md#steps), including its notes for certification. Before submitting, install this version over the one in the Store on a real PC with a synthetic graph, and check:

- the graph opens
- a pairing made before the update still sends
- the windows work: 3D view, doctor's letter with PDF and print, anamnesis, saving a file, Windows Hello
