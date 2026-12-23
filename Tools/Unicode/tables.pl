#!/usr/bin/env perl
# Writes Runtime/Typography/UnicodeTables.cs from the Unicode Character Database that comes with Perl:
#   perl Tools/Unicode/tables.pl > Runtime/Typography/UnicodeTables.cs
use strict; use warnings;
use Unicode::UCD qw(prop_invmap charinfo);
use MIME::Base64;

my @bidi = qw(L R AL EN ES ET AN CS NSM BN B S WS ON LRE LRO RLE RLO PDF LRI RLI FSI PDI);
my @join = qw(U R L D C T);
my @break = qw(AL BK CR LF NL SP ZW WJ GL CM ZWJ BA BB HY CL CP EX IN IS NS NU OP PO PR QU SY HL ID EB EM H2 H3 JL JV JT RI CB B2);

# Ranges as pairs of varints, the length and the class, base64.
sub ranges {
    my ($names, @classes) = @_;                     # @classes: [start, class name]
    my %number; $number{$names->[$_]} = $_ for 0 .. $#$names;
    my ($bytes, $from, $class) = ('', 0, undef);
    my $put = sub { my $n = shift; while ($n > 127) { $bytes .= chr($n & 127 | 128); $n >>= 7 } $bytes .= chr($n) };
    for (@classes, [0x110000, undef]) {
        my $now = defined $_->[1] ? $number{$_->[1]} // die "class $_->[1]" : -1;
        next if defined $class && $now == $class;
        if (defined $class) { $put->($_->[0] - $from); $put->($class) }
        ($from, $class) = ($_->[0], $now);
    }
    my $text = encode_base64($bytes, '');
    return join " +\n", map { "        \"$_\"" } $text =~ /(.{1,160})/g;
}
sub property {
    my ($name, $map, $default) = @_;
    my ($list, $values) = prop_invmap($name);
    return map { [$list->[$_], $map->($values->[$_], $list->[$_])] } 0 .. $#$list;
}

my %short = (Left_To_Right=>'L', Right_To_Left=>'R', Arabic_Letter=>'AL', European_Number=>'EN', European_Separator=>'ES', European_Terminator=>'ET', Arabic_Number=>'AN', Common_Separator=>'CS',
    Nonspacing_Mark=>'NSM', Boundary_Neutral=>'BN', Paragraph_Separator=>'B', Segment_Separator=>'S', White_Space=>'WS', Other_Neutral=>'ON', Left_To_Right_Embedding=>'LRE', Left_To_Right_Override=>'LRO',
    Right_To_Left_Embedding=>'RLE', Right_To_Left_Override=>'RLO', Pop_Directional_Format=>'PDF', Left_To_Right_Isolate=>'LRI', Right_To_Left_Isolate=>'RLI', First_Strong_Isolate=>'FSI', Pop_Directional_Isolate=>'PDI');
my $bidi = ranges(\@bidi, property('Bidi_Class', sub { $short{$_[0]} // $_[0] }));
my %joining = (Non_Joining=>'U', Right_Joining=>'R', Left_Joining=>'L', Dual_Joining=>'D', Join_Causing=>'C', Transparent=>'T');
my $join = ranges(\@join, property('Joining_Type', sub { $joining{$_[0]} // $_[0] }));

# Line breaking: what needs a dictionary (SA) breaks at spaces only, its marks stay marks; the ambiguous and unknown are letters.
my @lines;
{
    my ($list, $values) = prop_invmap('Line_Break');
    my ($glist, $gvalues) = prop_invmap('General_Category');
    my %cut = map { $_ => 1 } @$list, @$glist;
    my ($i, $g) = (0, 0);
    my %full = (Alphabetic=>'AL', Ambiguous=>'AL', Unknown=>'AL', Surrogate=>'AL', Mandatory_Break=>'BK', Carriage_Return=>'CR', Line_Feed=>'LF', Next_Line=>'NL', Space=>'SP', ZWSpace=>'ZW', Word_Joiner=>'WJ',
        Glue=>'GL', Combining_Mark=>'CM', ZWJ=>'ZWJ', Break_After=>'BA', Break_Before=>'BB', Hyphen=>'HY', Close_Punctuation=>'CL', Close_Parenthesis=>'CP', Exclamation=>'EX', Inseparable=>'IN', Inseperable=>'IN', Infix_Numeric=>'IS',
        Nonstarter=>'NS', Conditional_Japanese_Starter=>'NS', Numeric=>'NU', Open_Punctuation=>'OP', Postfix_Numeric=>'PO', Prefix_Numeric=>'PR', Quotation=>'QU', Break_Symbols=>'SY', Hebrew_Letter=>'HL',
        Ideographic=>'ID', E_Base=>'EB', E_Modifier=>'EM', H2=>'H2', H3=>'H3', JL=>'JL', JV=>'JV', JT=>'JT', Regional_Indicator=>'RI', Contingent_Break=>'CB', Break_Both=>'B2',
        AI=>'AL', XX=>'AL', SG=>'AL', CJ=>'NS');
    for my $at (sort { $a <=> $b } keys %cut) {
        $i++ while $i < $#$list && $list->[$i + 1] <= $at;
        $g++ while $g < $#$glist && $glist->[$g + 1] <= $at;
        my $v = $values->[$i];
        my $c = $v eq 'SA' || $v eq 'Complex_Context' ? ($gvalues->[$g] =~ /^M[nc]$|^(Nonspacing|Spacing)_Mark$/ ? 'CM' : 'AL') : $full{$v} // $v;
        push @lines, [$at, $c];
    }
}
my $break = ranges(\@break, @lines);

# Pairs of characters: mirrored glyphs, and brackets with their kind.
sub pairs { my $text = ''; $text .= sprintf('\u%04X\u%04X', @$_) for @_; return join " +\n", map { "        \"$_\"" } $text =~ /((?:\\u....){1,26})/g }
my (@mirror, @open);
{
    my ($list, $values) = prop_invmap('Bidi_Mirroring_Glyph');
    my ($blist, $kinds) = prop_invmap('Bidi_Paired_Bracket_Type');
    for my $i (0 .. $#$list) {
        next unless $values->[$i];
        my $end = ($list->[$i + 1] // $list->[$i] + 1) - 1;
        push @mirror, [$_, $values->[$i] + $_ - $list->[$i]] for $list->[$i] .. $end;
    }
    my %other = map { $_->[0] => $_->[1] } @mirror;
    for my $i (0 .. $#$blist) {
        next unless $kinds->[$i] =~ /^o/i;
        push @open, [$_, $other{$_}] for $blist->[$i] .. $blist->[$i + 1] - 1;
    }
}

# Arabic: each letter's isolated, final, initial and medial form (0: none), and lam with alef.
my (%forms, @ligatures);
for my $code (0xFB50 .. 0xFDFB, 0xFE80 .. 0xFEFC) {
    my $info = charinfo($code) or next;
    next unless $info->{decomposition} =~ /^<(isolated|final|initial|medial)> ([0-9A-F ]+)$/;
    my ($form, @letters) = ($1, map { hex } split / /, $2);
    if (@letters == 1) { $forms{$letters[0]}{$form} //= $code }
    elsif (@letters == 2 && $letters[0] == 0x644 && $code >= 0xFEF5) { push @ligatures, [$letters[1], $code] if $form eq 'isolated' }
}
my @rows = map { my $l = $_; [$l, map { $forms{$l}{$_} // 0 } qw(isolated final initial medial)] } sort { $a <=> $b } keys %forms;
my $forms = join " +\n", map { '        "' . join('', map { sprintf '\u%04X', $_ } @$_) . '"' } @rows;

my ($m, $o, $l) = (pairs(@mirror), pairs(@open), pairs(@ligatures));
my $list = sub { join ', ', @_ };
print <<"END";
// Generated by Tools/Unicode/tables.pl from the Unicode Character Database @{[Unicode::UCD::UnicodeVersion()]}. Do not edit.
// Copyright (c) 1991-2022 Unicode, Inc.; under the Unicode licence, ThirdParty/Unicode/UNICODE-LICENSE.txt.
namespace CodexEngine.Typography;

/// <summary>Bidi_Class (UAX #9).</summary>
enum BidiClass : byte { @{[$list->(@bidi)]} }
/// <summary>Joining_Type: none, right, left, dual, causing, transparent.</summary>
enum JoiningType : byte { @{[$list->(@join)]} }
/// <summary>Line_Break (UAX #14), with the classes that need a dictionary or a choice made letters, or marks.</summary>
enum BreakClass : byte { @{[$list->(@break)]} }

static partial class UnicodeData
{
    // Runs of code points from 0: the length and the class, each 7 bits a byte.
    const string BidiRanges =
$bidi;
    const string JoiningRanges =
$join;
    const string BreakRanges =
$break;

    /// <summary>A character and its mirror image, in order.</summary>
    const string Mirrors =
$m;
    /// <summary>An opening bracket and what closes it.</summary>
    const string Brackets =
$o;
    /// <summary>An Arabic letter and its isolated, final, initial and medial form, in order; \\0 where there is none.</summary>
    const string ArabicForms =
$forms;
    /// <summary>What follows a lam, and the two as one, isolated (the final form is the next code point).</summary>
    const string LamAlefs =
$l;
}
END
